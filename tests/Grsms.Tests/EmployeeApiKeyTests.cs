using System.Net;
using System.Net.Sockets;
using System.Text;
using Grsms.Application.Settings;
using Grsms.Infrastructure.EmployeeApi;

namespace Grsms.Tests;

/// <summary>
/// 2 Dec 2026: Administration → Employee API sends an API key (the API answered 401 Unauthorized without one). The header rule,
/// and the real client against a small local server that only answers with the right key.
/// </summary>
public class EmployeeApiKeyTests
{
    [Fact]
    public void The_key_goes_in_the_chosen_header_as_Bearer_for_Authorization()
    {
        Assert.Null(EmployeeApiService.AuthHeader("Authorization", null));
        Assert.Null(EmployeeApiService.AuthHeader("Authorization", "   "));
        Assert.Equal(("Authorization", "Bearer abc123"), EmployeeApiService.AuthHeader("Authorization", " abc123 "));
        Assert.Equal(("Authorization", "Bearer abc123"), EmployeeApiService.AuthHeader(null, "abc123")); // the default header
        Assert.Equal(("Authorization", "Basic dXNlcjpwYXNz"), EmployeeApiService.AuthHeader("Authorization", "Basic dXNlcjpwYXNz")); // another scheme, as it is
        Assert.Equal(("x-api-key", "abc123"), EmployeeApiService.AuthHeader("x-api-key", "abc123"));
    }

    [Fact]
    public async Task Test_the_API_key_says_whether_it_works_is_refused_or_reaches_the_wrong_address_and_saves_nothing()
    {
        // 2 Dec 2026: an API that wants the key in x-api-key; the list is at /api/employees, the root /api answers 404.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                using var socket = await listener.AcceptTcpClientAsync();
                var stream = socket.GetStream();
                var buffer = new byte[8192];
                var request = Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer));
                var keyOk = request.Contains("x-api-key: k-123", StringComparison.OrdinalIgnoreCase);
                var list = request.StartsWith("GET /api/employees ", StringComparison.Ordinal);
                var (status, body) = !keyOk ? ("401 Unauthorized", "{\"success\":false,\"message\":\"Invalid API key.\"}")
                    : list ? ("200 OK", "[{\"staffNo\":\"GREL-1\"},{\"staffNo\":\"GREL-2\"}]") : ("404 Not Found", "{\"message\":\"Not found\"}");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
            }
        });

        using var db = new Infrastructure.TestDatabase();
        db.CurrentUser.SignInAs("sa", "Super Admin", Grsms.Domain.Security.Roles.SuperAdmin);
        var list = $"http://127.0.0.1:{port}/api/employees";
        using (var scope = db.NewScope())
        {
            var api = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<EmployeeApiService>(scope.ServiceProvider);
            var refused = await api.TestKeyAsync(list, "wrong-key", "x-api-key");
            Assert.Equal((EmployeeApiService.KeyTestOutcome.Refused, 401), (refused.Outcome, refused.Status));
            Assert.Contains("Invalid API key.", refused.Message);
            Assert.DoesNotContain("wrong-key", refused.Message);

            var works = await api.TestKeyAsync(list, "k-123", "x-api-key");
            Assert.Equal(EmployeeApiService.KeyTestOutcome.Works, works.Outcome);
            Assert.Contains("2 record(s)", works.Message);
            Assert.DoesNotContain("k-123", works.Message);

            var root = await api.TestKeyAsync($"http://127.0.0.1:{port}/api", "k-123", "x-api-key");
            Assert.Equal((EmployeeApiService.KeyTestOutcome.WrongAddress, 404), (root.Outcome, root.Status));

            Assert.Equal(EmployeeApiService.KeyTestOutcome.NotReady, (await api.TestKeyAsync(list, "", "x-api-key")).Outcome); // no key typed or saved
        }
        using (var scope = db.NewScope())
        {
            var store = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ISettingsStore>(scope.ServiceProvider);
            Assert.Null(store.Get(Grsms.Domain.Settings.SettingCatalogue.EmployeeApiKey)); // a test saves nothing
        }
        db.CurrentUser.SignInAs("hr", "HR Manager", Grsms.Domain.Security.Roles.HrManager);
        using (var scope = db.NewScope())
            Assert.Equal(EmployeeApiService.KeyTestOutcome.NotReady,
                (await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<EmployeeApiService>(scope.ServiceProvider)
                    .TestKeyAsync(list, "k-123", "x-api-key")).Outcome); // Super Admin only
        await server;
        listener.Stop();
    }

    [Fact]
    public async Task The_client_sends_the_key_and_the_API_answers()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                using var socket = await listener.AcceptTcpClientAsync();
                var stream = socket.GetStream();
                var buffer = new byte[8192];
                var read = await stream.ReadAsync(buffer);
                var request = Encoding.ASCII.GetString(buffer, 0, read);
                var ok = request.Contains("Authorization: Bearer secret-key-1", StringComparison.OrdinalIgnoreCase)
                         || request.Contains("GET /api/employees?api_key=secret-key-1 ", StringComparison.Ordinal);
                var body = ok ? "[{\"staffNo\":\"GREL-1\",\"name\":\"Ama Mensah\"}]"
                              : request.Contains("secret-key-1") ? "{\"message\":\"Invalid key secret-key-1\"}" : "{\"message\":\"Missing key\"}";
                var reply = ok ? $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"
                               : $"HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: ApiKey realm=\"datahub\"\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
            }
        });

        var client = new EmployeeApiClient();
        var url = $"http://127.0.0.1:{port}/api/employees";
        var refused = await client.GetAsync(url, TimeSpan.FromSeconds(10));
        Assert.Equal(401, refused.StatusCode);
        // The refusal says what the API asks for, in its own words.
        Assert.Contains("It asks for: ApiKey realm=\"datahub\"", refused.Error);
        Assert.Contains("Missing key", refused.Error);

        // A key in the wrong header: the API repeats it, the message blanks it out.
        var wrong = await client.GetAsync(url, TimeSpan.FromSeconds(10), auth: EmployeeApiService.AuthHeader("x-api-key", "secret-key-1"));
        Assert.Equal(401, wrong.StatusCode);
        Assert.DoesNotContain("secret-key-1", wrong.Error);
        Assert.Contains("Invalid key [key]", wrong.Error);

        var answered = await client.GetAsync(url, TimeSpan.FromSeconds(10), auth: EmployeeApiService.AuthHeader("Authorization", "secret-key-1"));
        Assert.Null(answered.Error);
        Assert.Contains("Ama Mensah", answered.Body);

        // "?api_key": the key goes in the address, and no header is sent.
        var inAddress = await client.GetAsync(EmployeeApiService.WithQuery(url, "api_key", "secret-key-1"), TimeSpan.FromSeconds(10), auth: ("?api_key", "secret-key-1"));
        Assert.Null(inAddress.Error);

        var rows = EmployeeApiService.Parse(answered.Body!);
        Assert.True(rows.Succeeded);
        Assert.Equal(1, rows.TotalRows);
        await server;
        listener.Stop();
    }
}
