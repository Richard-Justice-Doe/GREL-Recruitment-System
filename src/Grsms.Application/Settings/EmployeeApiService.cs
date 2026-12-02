using System.Text.Json;
using Grsms.Application.Common;
using Grsms.Domain.Settings;

namespace Grsms.Application.Settings;

/// <summary>The outcome of one call to the Employee API: the table to show, or why it failed.</summary>
public record EmployeeApiResult(bool Succeeded, string? Error, int? StatusCode, long ElapsedMs, int TotalRows,
    IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public static EmployeeApiResult Failed(string error, int? status = null, long ms = 0) => new(false, error, status, ms, 0, [], []);
}

/// <summary>Sends the GET request to the Employee API. Implemented in Infrastructure.</summary>
public interface IEmployeeApiClient
{
    /// <summary>The response body as text, or an error message. Never throws for network problems.</summary>
    /// <param name="auth">2 Dec 2026: the header carrying the API key (name, value), or null for no key. Never logged or shown.</param>
    Task<(string? Body, int? StatusCode, string? Error)> GetAsync(string url, TimeSpan timeout, CancellationToken ct = default,
        (string Name, string Value)? auth = null);
}

/// <summary>
/// 30 November 2026: Administration → Employee API. Pulls the employee list from GREL's employee API and shows it as a table
/// (preview only: nothing is written to the GRSMS database). The API needs no sign-in. The response layout is not fixed: a JSON
/// array of records, or an object holding one (e.g. {"data":[…]}), is shown with one column per field.
/// The URL is saved through <see cref="SystemSettingsService"/> (Super Admin only, audited like every other setting).
/// </summary>
public class EmployeeApiService(ISettingsStore store, SystemSettingsService settings, IEmployeeApiClient client)
{
    public const int MaxRows = 500;
    public const int MaxColumns = 30;
    private const int MaxCellLength = 200;

    public bool CanManage => settings.CanManage;

    public IReadOnlyList<SettingRowDto> GetFields() => settings.GetGroup(SettingCatalogue.EmployeeApiGroup);

    public Task<Result> SaveAsync(IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var url = values.GetValueOrDefault(SettingCatalogue.EmployeeApiUrl)?.Trim();
        if (!string.IsNullOrEmpty(url) && !IsHttpUrl(url))
            return Task.FromResult(Result.Failure("Employee list URL: enter a full address starting with http:// or https://."));
        var header = values.GetValueOrDefault(SettingCatalogue.EmployeeApiKeyHeader)?.Trim();
        if (!string.IsNullOrEmpty(header) && !IsHeaderName(header.StartsWith('?') ? header[1..] : header))
            return Task.FromResult(Result.Failure("Header: use a header name only, e.g. Authorization or x-api-key (letters, digits and - only)."));
        var key = values.GetValueOrDefault(SettingCatalogue.EmployeeApiKey);
        if (key is not null && key.Any(char.IsControl))
            return Task.FromResult(Result.Failure("API key: paste the key on one line."));
        return settings.SaveGroupAsync(SettingCatalogue.EmployeeApiGroup, values, ct);
    }

    /// <summary>
    /// 2 Dec 2026: the header that carries the API key, or null when no key is saved. With "Authorization" (the default), a key
    /// that is one word is sent as "Bearer &lt;key&gt;"; a value with a space (e.g. "Basic abc…") is sent as it is. Any other header
    /// (e.g. x-api-key) carries the key as it is.
    /// </summary>
    public static (string Name, string Value)? AuthHeader(string? headerName, string? key)
    {
        key = key?.Trim();
        if (string.IsNullOrEmpty(key)) return null;
        var name = string.IsNullOrWhiteSpace(headerName) ? "Authorization" : headerName.Trim();
        var value = name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && !key.Contains(' ') ? $"Bearer {key}" : key;
        return (name, value);
    }

    /// <summary>The URL with one more query-string parameter (encoded).</summary>
    public static string WithQuery(string url, string name, string value) =>
        url + (url.Contains('?') ? "&" : "?") + Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value);

    /// <summary>2 Dec 2026: removes the saved API key (Super Admin).</summary>
    public Task<Result> ClearKeyAsync(CancellationToken ct = default) => settings.ClearSecretAsync(SettingCatalogue.EmployeeApiKey, ct);

    private static bool IsHeaderName(string s) => s.Length <= 100 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public async Task<EmployeeApiResult> PullAsync(CancellationToken ct = default)
    {
        var url = store.Get(SettingCatalogue.EmployeeApiUrl)?.Trim();
        if (string.IsNullOrEmpty(url)) return EmployeeApiResult.Failed("Enter and save the Employee list URL first.");
        if (!IsHttpUrl(url)) return EmployeeApiResult.Failed("The saved URL is not a full http:// or https:// address.");

        var seconds = store.GetInt(SettingCatalogue.EmployeeApiTimeoutSeconds);
        var timeout = TimeSpan.FromSeconds(seconds is >= 1 and <= 300 ? seconds : 30);

        var started = DateTime.UtcNow;
        var key = store.Get(SettingCatalogue.EmployeeApiKey)?.Trim();
        var (body, status, error, auth) = await SendAsync(url, store.Get(SettingCatalogue.EmployeeApiKeyHeader)?.Trim(), key, timeout, ct);
        var ms = (long)(DateTime.UtcNow - started).TotalMilliseconds;
        if (error is not null)
            return EmployeeApiResult.Failed(status is 401 or 403
                ? error + (auth is null
                    ? " The API needs a key: enter the API key above and save."
                    : auth.Value.Name.StartsWith('?')
                        ? $" The API refused the key sent in the address as \"{auth.Value.Name[1..]}\": check the key, and where the API expects it."
                        : $" The API refused the key sent in the \"{auth.Value.Name}\" header: check the key, and the header the API expects.")
                : error, status, ms);
        return Parse(body ?? "", status, ms);
    }

    /// <summary>One request with the key where <paramref name="headerSetting"/> says ("Authorization", "x-api-key", "?api_key"…).</summary>
    private async Task<(string? Body, int? Status, string? Error, (string Name, string Value)? Auth)> SendAsync(
        string url, string? headerSetting, string? key, TimeSpan timeout, CancellationToken ct)
    {
        (string Name, string Value)? auth;
        if (headerSetting is { Length: > 1 } q && q.StartsWith('?') && !string.IsNullOrEmpty(key))
        {
            // 2 Dec 2026: "?api_key" = the key goes in the address (query string) instead of a header.
            url = WithQuery(url, q[1..], key);
            auth = (q, key); // only so a refusal message can blank the key out; no header is sent for "?…"
        }
        else auth = AuthHeader(headerSetting, key);
        var (body, status, error) = await client.GetAsync(url, timeout, ct, auth);
        if (error is not null && key is { Length: >= 4 })
            error = error.Replace(key, "[key]", StringComparison.Ordinal).Replace(Uri.EscapeDataString(key), "[key]", StringComparison.Ordinal);
        return (body, status, error, auth);
    }

    public enum KeyTestOutcome { Works, Refused, WrongAddress, NoAnswer, NotReady }

    /// <summary>The answer of "Test the API key": what happened, in words, and the HTTP status.</summary>
    public sealed record KeyTestResult(KeyTestOutcome Outcome, string Message, int? Status);

    /// <summary>
    /// 2 Dec 2026: "Test the API key". Sends ONE request with the values on the form, nothing saved: the key typed in (or the saved
    /// one when the box is empty), the header and the URL (or the saved ones when empty). Super Admin only (a key typed in is sent).
    /// Works = 2xx (with how many employees came back); Refused = 401/403 (with the API's own reason); WrongAddress = any other
    /// answer (the key got through, but the URL is not the employee list). The key is never in a message.
    /// </summary>
    public async Task<KeyTestResult> TestKeyAsync(string? url, string? key, string? header, CancellationToken ct = default)
    {
        if (!CanManage) return new(KeyTestOutcome.NotReady, "Only a Super Admin can test the API key.", null);
        url = string.IsNullOrWhiteSpace(url) ? store.Get(SettingCatalogue.EmployeeApiUrl)?.Trim() : url.Trim();
        key = string.IsNullOrWhiteSpace(key) ? store.Get(SettingCatalogue.EmployeeApiKey)?.Trim() : key.Trim();
        header = string.IsNullOrWhiteSpace(header) ? store.Get(SettingCatalogue.EmployeeApiKeyHeader)?.Trim() : header.Trim();
        if (string.IsNullOrEmpty(url) || !IsHttpUrl(url)) return new(KeyTestOutcome.NotReady, "Enter a full http:// or https:// Employee list URL.", null);
        if (string.IsNullOrEmpty(key)) return new(KeyTestOutcome.NotReady, "Type the API key (or save one) first.", null);
        if (!string.IsNullOrEmpty(header) && !IsHeaderName(header.StartsWith('?') ? header[1..] : header))
            return new(KeyTestOutcome.NotReady, "Header: use a header name only, e.g. Authorization or x-api-key (or ?api_key for the address).", null);
        var seconds = store.GetInt(SettingCatalogue.EmployeeApiTimeoutSeconds);
        var timeout = TimeSpan.FromSeconds(seconds is >= 1 and <= 300 ? seconds : 30);

        var (body, status, error, auth) = await SendAsync(url, header, key, timeout, ct);
        var where = auth is { } a && a.Name.StartsWith('?') ? $"in the address as \"{a.Name[1..]}\"" : $"in the \"{auth?.Name ?? "Authorization"}\" header";
        if (error is null)
        {
            var rows = Parse(body ?? "", status);
            return new(KeyTestOutcome.Works, rows.Succeeded
                ? $"The key works (sent {where}): the API answered {status} with {rows.TotalRows} record(s)."
                : $"The key works (sent {where}): the API answered {status}, but not with a list GRSMS can read: {rows.Error}", status);
        }
        if (status is 401 or 403)
            return new(KeyTestOutcome.Refused, $"The API refused the key (sent {where}). {error}", status);
        if (status is not null)
            return new(KeyTestOutcome.WrongAddress, $"The key was accepted (sent {where}), but this URL answered {status}: it is probably not the employee list. " +
                                                    $"Enter the full address of the employee list. {error}", status);
        return new(KeyTestOutcome.NoAnswer, error, null);
    }

    /// <summary>Turns the JSON into columns and rows. Public for tests.</summary>
    public static EmployeeApiResult Parse(string json, int? status = 200, long ms = 0)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return EmployeeApiResult.Failed("The API answered, but not with JSON.", status, ms); }

        using (doc)
        {
            var items = FindList(doc.RootElement);
            if (items is null) return EmployeeApiResult.Failed("The API answered with JSON, but no list of employees was found in it.", status, ms);

            var all = items.Value.EnumerateArray().ToList();
            var shown = all.Take(MaxRows).ToList();

            var columns = new List<string>();
            foreach (var item in shown)
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                foreach (var p in item.EnumerateObject())
                    if (columns.Count < MaxColumns && !columns.Contains(p.Name)) columns.Add(p.Name);
            }
            if (columns.Count == 0) columns.Add("Value"); // a list of plain values

            var rows = shown.Select(item => (IReadOnlyList<string>)columns.Select(c => Cell(item, c)).ToList()).ToList();
            return new EmployeeApiResult(true, null, status, ms, all.Count, columns, rows);
        }
    }

    /// <summary>The root if it is an array, otherwise the first array property (e.g. data, employees, items, results).</summary>
    private static JsonElement? FindList(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "data", "employees", "items", "results", "records", "value" })
            foreach (var p in root.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Array && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        foreach (var p in root.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.Array) return p.Value;
        foreach (var p in root.EnumerateObject()) // one level deeper, e.g. {"result":{"employees":[…]}}
            if (p.Value.ValueKind == JsonValueKind.Object && FindList(p.Value) is { } inner) return inner;
        return null;
    }

    private static string Cell(JsonElement item, string column)
    {
        JsonElement value;
        if (item.ValueKind == JsonValueKind.Object)
        {
            if (!item.TryGetProperty(column, out value)) return "";
        }
        else value = item;

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => value.GetRawText()
        };
        return text.Length > MaxCellLength ? text[..MaxCellLength] + "…" : text;
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
