using Grsms.Application.Settings;

namespace Grsms.Infrastructure.EmployeeApi;

/// <summary>30 November 2026: sends the GET request to GREL's employee API (with the API key in a header since 2 Dec 2026). The body is limited to 10 MB.</summary>
public class EmployeeApiClient : IEmployeeApiClient
{
    private const long MaxBytes = 10 * 1024 * 1024;
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan // each call sets its own timeout below
    };

    /// <summary>
    /// 2 Dec 2026: why the API refused, in its own words: what it asks for (the WWW-Authenticate header, e.g. "Bearer" or
    /// "Basic realm=…") and the start of its answer. The key is blanked out wherever it appears.
    /// </summary>
    private static async Task<string> RefusalAsync(HttpResponseMessage response, (string Name, string Value)? auth, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var message = $"The API answered {status} {response.ReasonPhrase}.";
        var asks = string.Join(", ", response.Headers.WwwAuthenticate.Select(h => h.ToString()));
        if (asks.Length > 0) message += $" It asks for: {asks}.";
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            body = System.Text.RegularExpressions.Regex.Replace(body, "<[^>]+>", " "); // an HTML error page: its text only
            body = System.Text.RegularExpressions.Regex.Replace(body, @"\s+", " ").Trim();
            if (body.Length > 300) body = body[..300] + "…";
            if (body.Length > 0) message += $" The API said: \"{body}\"";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* no body: the status says enough */ }
        if (auth is { } a)
        {
            message = message.Replace(a.Value, "[key]", StringComparison.Ordinal);
            var bare = a.Value.StartsWith("Bearer ", StringComparison.Ordinal) ? a.Value[7..] : a.Value;
            if (bare.Length >= 4) message = message.Replace(bare, "[key]", StringComparison.Ordinal);
        }
        return message;
    }

    public async Task<(string? Body, int? StatusCode, string? Error)> GetAsync(string url, TimeSpan timeout, CancellationToken ct = default,
        (string Name, string Value)? auth = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/json");
            // 2 Dec 2026: the API key (Administration → Employee API). Never logged; the error messages never contain it.
            // A name starting with "?" means the key is already in the address (query string): no header then.
            if (auth is { } a && !a.Name.StartsWith('?') && !request.Headers.TryAddWithoutValidation(a.Name, a.Value))
                return (null, null, $"The key could not be sent in the \"{a.Name}\" header.");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode) return (null, status, await RefusalAsync(response, auth, cts.Token));
            if (response.Content.Headers.ContentLength > MaxBytes) return (null, status, "The API's answer is larger than 10 MB.");

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cts.Token)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxBytes) return (null, status, "The API's answer is larger than 10 MB.");
            }
            return (System.Text.Encoding.UTF8.GetString(buffer.ToArray()), status, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, null, $"The API did not answer within {(int)timeout.TotalSeconds} seconds.");
        }
        catch (HttpRequestException ex)
        {
            return (null, null, $"Could not reach the API: {ex.Message}");
        }
    }
}
