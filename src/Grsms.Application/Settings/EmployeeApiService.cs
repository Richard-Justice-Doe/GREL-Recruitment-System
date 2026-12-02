using System.Text.Json;
using Grsms.Application.Common;
using Grsms.Domain.Settings;

namespace Grsms.Application.Settings;

/// <summary>The outcome of one call to the Employee API: the table to show, or why it failed.</summary>
public record EmployeeApiResult(bool Succeeded, string? Error, int? StatusCode, long ElapsedMs, int TotalRows,
    IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, int Pages = 1)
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
    public const int MaxRows = 2000; // 2 Dec 2026: was 500; the preview shows the whole list (every page)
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
        var (body, status, error, ms, pages) = await FetchAsync(ct);
        return error is not null ? EmployeeApiResult.Failed(error, status, ms) : Parse(body ?? "", status, ms) with { Pages = pages };
    }

    /// <summary>At most this many pages are read from an API that sends its list a page at a time.</summary>
    public const int MaxPages = 500;

    /// <summary>
    /// GETs the saved URL with the saved key, then, 2 Dec 2026, every further page when the API sends its list a page at a time (GREL's
    /// Data Hub sends 50 per page). The next page is found from what the API says: a "next" link (same server only, since the key goes
    /// with it), or its paging details (page / totalPages / total / pageSize / offset, at the top or under meta / pagination). An API
    /// that says nothing is asked once for page=2: if that adds no new records, or fails, the first page was the whole list.
    /// Returns every record as one JSON array, or why it failed (in words, the key blanked out).
    /// </summary>
    private async Task<(string? Body, int? Status, string? Error, long Ms, int Pages)> FetchAsync(CancellationToken ct)
    {
        var url = store.Get(SettingCatalogue.EmployeeApiUrl)?.Trim();
        if (string.IsNullOrEmpty(url)) return (null, null, "Enter and save the Employee list URL first.", 0, 0);
        if (!IsHttpUrl(url)) return (null, null, "The saved URL is not a full http:// or https:// address.", 0, 0);

        var seconds = store.GetInt(SettingCatalogue.EmployeeApiTimeoutSeconds);
        var timeout = TimeSpan.FromSeconds(seconds is >= 1 and <= 300 ? seconds : 30);
        var started = DateTime.UtcNow;
        long Ms() => (long)(DateTime.UtcNow - started).TotalMilliseconds;
        var key = store.Get(SettingCatalogue.EmployeeApiKey)?.Trim();
        var header = store.Get(SettingCatalogue.EmployeeApiKeyHeader)?.Trim();

        var items = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var (pageUrl, pages, probing, status) = ((string?)url, 0, false, (int?)null);
        while (pageUrl is not null && pages < MaxPages)
        {
            var (body, pageStatus, error, auth) = await SendAsync(pageUrl, header, key, timeout, ct);
            if (error is not null)
            {
                if (probing) break; // the API does not page this way: the first page was everything
                if (pages > 0) return (null, pageStatus, $"Page {pages + 1} of the list could not be read: {error}", Ms(), pages);
                if (pageStatus is 401 or 403)
                    error += auth is null
                        ? " The API needs a key: enter the API key above and save."
                        : auth.Value.Name.StartsWith('?')
                            ? $" The API refused the key sent in the address as \"{auth.Value.Name[1..]}\": check the key, and where the API expects it."
                            : $" The API refused the key sent in the \"{auth.Value.Name}\" header: check the key, and the header the API expects.";
                return (null, pageStatus, error, Ms(), 0);
            }
            status ??= pageStatus;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(body ?? ""); }
            catch (JsonException)
            {
                if (pages == 0) return (body, status, null, Ms(), 1); // Parse says "not JSON"
                if (probing) break;
                return (null, pageStatus, $"Page {pages + 1} of the list was not JSON.", Ms(), pages);
            }
            using (doc)
            {
                var list = FindList(doc.RootElement);
                if (list is null)
                {
                    if (pages == 0) return (body, status, null, Ms(), 1); // Parse says "no list"
                    break;
                }
                var count = 0;
                var fresh = 0;
                foreach (var item in list.Value.EnumerateArray())
                {
                    count++;
                    var raw = item.GetRawText();
                    if (seen.Add(raw)) { items.Add(raw); fresh++; }
                }
                if (fresh == 0 && pages > 0) break; // an empty page, or the API ignored the page number
                pages++;
                (pageUrl, probing) = NextPage(doc.RootElement, url, pageUrl, pages, count, items.Count);
            }
        }
        return ("[" + string.Join(",", items) + "]", status, null, Ms(), pages);
    }

    private static readonly string[] PagingObjects = ["meta", "pagination", "paging", "pageInfo", "page_info", "links", "_links"];

    /// <summary>The address of the page after <paramref name="pageNumber"/>, and whether it is only a guess (the API said nothing).</summary>
    private static (string? Url, bool Probing) NextPage(JsonElement root, string baseUrl, string pageUrl, int pageNumber, int pageCount, int total)
    {
        if (root.ValueKind != JsonValueKind.Object) return pageNumber == 1 && pageCount > 0 ? (SetQuery(baseUrl, "page", "2"), true) : (null, false);
        var scopes = new List<JsonElement> { root };
        foreach (var p in root.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.Object && PagingObjects.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) scopes.Add(p.Value);

        // 1. A "next" link: followed only on the same server as the saved URL (the key is sent with it).
        foreach (var scope in scopes)
            foreach (var p in scope.EnumerateObject())
                if (p.Name.ToLowerInvariant() is "next" or "nextpage" or "nextpageurl" or "next_page_url" or "nextlink" or "@odata.nextlink" or "next_url")
                {
                    var link = p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("href", out var href) ? href : p.Value;
                    if (link.ValueKind == JsonValueKind.Null || (link.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(link.GetString())) ||
                        link.ValueKind == JsonValueKind.False) return (null, false); // the API says this was the last page
                    if (link.ValueKind == JsonValueKind.Number) return (SetQuery(baseUrl, "page", link.GetRawText()), false);
                    if (link.ValueKind == JsonValueKind.String && Uri.TryCreate(new Uri(pageUrl), link.GetString(), out var next) &&
                        Uri.TryCreate(baseUrl, UriKind.Absolute, out var start) && next.Scheme == start.Scheme && next.Host == start.Host && next.Port == start.Port)
                        return (next.ToString(), false);
                }

        // 2. Paging details.
        (string Name, long Value)? Number(params string[] names)
        {
            foreach (var scope in scopes)
                foreach (var p in scope.EnumerateObject())
                    if (names.Contains(p.Name, StringComparer.OrdinalIgnoreCase) &&
                        (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out var n) ||
                         p.Value.ValueKind == JsonValueKind.String && long.TryParse(p.Value.GetString(), out n)))
                        return (p.Name, n);
            return null;
        }
        var page = Number("page", "currentPage", "current_page", "pageNumber", "page_number", "pageIndex", "pageNo");
        var size = Number("pageSize", "page_size", "perPage", "per_page", "limit", "size");
        var offset = Number("offset", "skip", "start");
        var totalPages = Number("totalPages", "total_pages", "lastPage", "last_page", "pageCount", "pages");
        var totalRecords = Number("total", "totalCount", "total_count", "totalRecords", "totalItems", "total_items", "recordCount", "count");
        if (totalRecords is { } t && t.Value == pageCount && pageNumber == 1 && totalPages is null && page is null) totalRecords = null; // "count" of this page only

        if (page is null && size is null && offset is null && totalPages is null && totalRecords is null)
            return pageNumber == 1 && pageCount > 0 ? (SetQuery(baseUrl, "page", "2"), true) : (null, false);

        var more = totalPages is { } tp ? (page?.Value ?? pageNumber) < tp.Value + (page is { Name: var pn } && pn.Contains("index", StringComparison.OrdinalIgnoreCase) ? -1 : 0)
                 : totalRecords is { } tr ? total < tr.Value
                 : pageCount > 0 && (size is null || pageCount >= size.Value.Value);
        if (!more) return (null, false);

        var url = pageUrl;
        if (offset is { } o && page is null) url = SetQuery(url, QueryName(o.Name), (o.Value + pageCount).ToString());
        else
        {
            var name = page is { } pg ? QueryName(pg.Name) : "page";
            url = SetQuery(url, name, ((page?.Value ?? pageNumber) + 1).ToString());
        }
        if (size is { } s) url = SetQuery(url, QueryName(s.Name), s.Value.ToString());
        return (url, false);
    }

    /// <summary>The query-string name for a paging field ("currentPage" is asked for as "page").</summary>
    private static string QueryName(string field) => field.ToLowerInvariant() switch
    {
        "currentpage" or "current_page" or "pageno" => "page",
        _ => field
    };

    /// <summary>The URL with one query-string parameter set (replaced when present, added otherwise).</summary>
    public static string SetQuery(string url, string name, string value)
    {
        var q = url.IndexOf('?');
        var path = q < 0 ? url : url[..q];
        var parts = q < 0 ? [] : url[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
        var encoded = Uri.EscapeDataString(name);
        parts.RemoveAll(p => string.Equals(Uri.UnescapeDataString(p.Split('=')[0]), name, StringComparison.OrdinalIgnoreCase));
        parts.Add(encoded + "=" + Uri.EscapeDataString(value));
        return path + "?" + string.Join("&", parts);
    }

    /// <summary>
    /// 2 Dec 2026 (Import into Employees): every record of the list, each as field name → text (field names in any case), or why
    /// the list could not be read. Unlike the preview, no row or column limit below <paramref name="maxRows"/>.
    /// </summary>
    public async Task<(IReadOnlyList<IReadOnlyDictionary<string, string>> Records, string? Error)> ReadRecordsAsync(int maxRows, CancellationToken ct = default)
    {
        var (body, status, error, _, _) = await FetchAsync(ct);
        if (error is not null) return ([], error + (status is { } s ? $" (HTTP {s})" : ""));
        return ToRecords(body ?? "", maxRows);
    }

    /// <summary>The JSON list as records (field name → text). Public for tests.</summary>
    public static (IReadOnlyList<IReadOnlyDictionary<string, string>> Records, string? Error) ToRecords(string json, int maxRows)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return ([], "The API answered, but not with JSON."); }
        using (doc)
        {
            if (FindList(doc.RootElement) is not { } items) return ([], "The API answered with JSON, but no list of employees was found in it.");
            var all = items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).ToList();
            if (all.Count > maxRows) return ([], $"The API returned {all.Count} employees; GRSMS imports at most {maxRows} at a time.");
            return (all.Select(item =>
            {
                var record = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in item.EnumerateObject())
                    record[p.Name] = p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString()?.Trim() ?? "",
                        JsonValueKind.Null or JsonValueKind.Undefined => "",
                        _ => p.Value.GetRawText()
                    };
                return (IReadOnlyDictionary<string, string>)record;
            }).ToList(), null);
        }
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
