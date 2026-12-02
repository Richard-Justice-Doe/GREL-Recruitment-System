using System.Net;
using System.Net.Sockets;
using System.Text;
using Grsms.Application.Settings;
using Grsms.Domain.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// 2 Dec 2026: GREL's Data Hub sends its employee list 50 at a time, and GRSMS only read the first page. Pull and Import now read
/// every page, from whatever the API says about its paging (details, a next link), or by asking once for page=2 when it says nothing.
/// </summary>
public class EmployeeApiPagingTests
{
    /// <summary>A small local API: answers each GET with <paramref name="answer"/>(path and query) until the test ends.</summary>
    private static (string Url, List<string> Requests, Action Stop) Serve(Func<string, (int Status, string Body)> answer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = new List<string>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient socket;
                try { socket = await listener.AcceptTcpClientAsync(); }
                catch { return; }
                using (socket)
                {
                    var stream = socket.GetStream();
                    var buffer = new byte[8192];
                    var request = Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer));
                    var target = request.Split(' ')[1];
                    lock (requests) requests.Add(target);
                    var (status, body) = answer(target);
                    var bytes = Encoding.UTF8.GetBytes(body);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
                    await stream.WriteAsync(bytes);
                }
            }
        });
        return ($"http://127.0.0.1:{port}/api/v1/employees", requests, listener.Stop);
    }

    private static string People(int from, int count) =>
        "[" + string.Join(",", Enumerable.Range(from, count).Select(i => $"{{\"employeeId\":\"DH-{i}\",\"fullName\":\"Person {i}\"}}")) + "]";

    private static int Page(string target) =>
        target.Split('?').Skip(1).SelectMany(q => q.Split('&')).Where(p => p.StartsWith("page=")).Select(p => int.Parse(p[5..])).FirstOrDefault(1);

    private static async Task<EmployeeApiResult> PullAsync(string url)
    {
        using var db = new Infrastructure.TestDatabase();
        db.CurrentUser.SignInAs("sa", "Super Admin", Domain.Security.Roles.SuperAdmin);
        using (var scope = db.NewScope())
            await scope.ServiceProvider.GetRequiredService<ISettingsStore>().SaveAsync(new Dictionary<string, string?>
            {
                [SettingCatalogue.EmployeeApiUrl] = url, [SettingCatalogue.EmployeeApiKey] = "k-1", [SettingCatalogue.EmployeeApiKeyHeader] = "X-Api-Key"
            });
        using (var scope = db.NewScope())
        {
            var api = scope.ServiceProvider.GetRequiredService<EmployeeApiService>();
            var (records, error) = await api.ReadRecordsAsync(5000);
            var pulled = await api.PullAsync();
            Assert.Equal(pulled.Succeeded, error is null);
            if (pulled.Succeeded) Assert.Equal(pulled.TotalRows, records.Count); // the import reads the same list as the preview
            return pulled;
        }
    }

    [Fact]
    public async Task Every_page_is_read_when_the_API_gives_its_paging_details()
    {
        // 120 people, 50 per page: {"success":true,"data":[…],"pagination":{"page":1,"pageSize":50,"total":120,"totalPages":3}}
        var (url, requests, stop) = Serve(t =>
        {
            var page = Page(t);
            var count = Math.Clamp(120 - (page - 1) * 50, 0, 50);
            return (200, $"{{\"success\":true,\"data\":{People((page - 1) * 50 + 1, count)},\"pagination\":{{\"page\":{page},\"pageSize\":50,\"total\":120,\"totalPages\":3}}}}");
        });
        var result = await PullAsync(url);
        stop();
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal((120, 3), (result.TotalRows, result.Pages));
        Assert.Contains(requests, r => r.EndsWith("/api/v1/employees?page=3&pageSize=50"));
    }

    [Fact]
    public async Task A_next_link_is_followed_on_the_same_server_only()
    {
        var (url, requests, stop) = Serve(t => Page(t) switch
        {
            1 => (200, $"{{\"data\":{People(1, 50)},\"links\":{{\"next\":\"/api/v1/employees?page=2\"}}}}"),
            2 => (200, $"{{\"data\":{People(51, 50)},\"links\":{{\"next\":\"https://elsewhere.example/steal?page=3\"}}}}"),
            _ => (200, "{\"data\":[]}")
        });
        var result = await PullAsync(url);
        stop();
        Assert.Equal((100, 2), (result.TotalRows, result.Pages)); // the link to another server is not followed (the key would go with it)
        Assert.DoesNotContain(requests, r => r.Contains("steal"));
    }

    [Fact]
    public async Task An_API_that_says_nothing_is_asked_once_for_page_2_and_a_whole_list_is_not_doubled()
    {
        // Pages that the API does not describe: page 2 brings more, page 3 is empty.
        var (url, _, stop) = Serve(t => (200, Page(t) switch { 1 => People(1, 50), 2 => People(51, 7), _ => "[]" }));
        var paged = await PullAsync(url);
        stop();
        Assert.Equal(57, paged.TotalRows);

        // The whole list at once, whatever the page asked for: read once, not twice.
        (url, _, stop) = Serve(_ => (200, People(1, 30)));
        var whole = await PullAsync(url);
        stop();
        Assert.Equal((30, 1), (whole.TotalRows, whole.Pages));

        // A page 2 the API refuses (e.g. 400): the first page was the whole list.
        (url, _, stop) = Serve(t => Page(t) == 1 ? (200, People(1, 12)) : (400, "{\"message\":\"Unknown parameter page\"}"));
        var refused = await PullAsync(url);
        stop();
        Assert.Equal(12, refused.TotalRows);
    }

    [Fact]
    public void Query_parameters_are_replaced_not_repeated()
    {
        Assert.Equal("https://x/api?page=2", EmployeeApiService.SetQuery("https://x/api", "page", "2"));
        Assert.Equal("https://x/api?status=active&page=3", EmployeeApiService.SetQuery("https://x/api?page=2&status=active", "page", "3"));
    }
}
