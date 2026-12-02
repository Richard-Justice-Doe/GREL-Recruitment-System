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
