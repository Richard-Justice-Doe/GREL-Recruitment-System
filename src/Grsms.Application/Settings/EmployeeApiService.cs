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
    Task<(string? Body, int? StatusCode, string? Error)> GetAsync(string url, TimeSpan timeout, CancellationToken ct = default);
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
        return settings.SaveGroupAsync(SettingCatalogue.EmployeeApiGroup, values, ct);
    }

    public async Task<EmployeeApiResult> PullAsync(CancellationToken ct = default)
    {
        var url = store.Get(SettingCatalogue.EmployeeApiUrl)?.Trim();
        if (string.IsNullOrEmpty(url)) return EmployeeApiResult.Failed("Enter and save the Employee list URL first.");
        if (!IsHttpUrl(url)) return EmployeeApiResult.Failed("The saved URL is not a full http:// or https:// address.");

        var seconds = store.GetInt(SettingCatalogue.EmployeeApiTimeoutSeconds);
        var timeout = TimeSpan.FromSeconds(seconds is >= 1 and <= 300 ? seconds : 30);

        var started = DateTime.UtcNow;
        var (body, status, error) = await client.GetAsync(url, timeout, ct);
        var ms = (long)(DateTime.UtcNow - started).TotalMilliseconds;
        if (error is not null) return EmployeeApiResult.Failed(error, status, ms);
        return Parse(body ?? "", status, ms);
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
