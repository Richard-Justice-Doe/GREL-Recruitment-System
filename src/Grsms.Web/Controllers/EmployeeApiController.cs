using Grsms.Application.Settings;
using Grsms.Domain.Settings;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Grsms.Web.Controllers;

/// <summary>
/// 30 November 2026: Administration → Employee API. The Super Admin saves the address of GREL's employee API; the Super Admin and
/// the Admin can pull the list and see it as a table (preview only, nothing is stored). The rules live in <see cref="EmployeeApiService"/>.
/// </summary>
[Authorize(Policy = Policies.SystemSettings)]
public class EmployeeApiController(EmployeeApiService api) : AppController
{
    public IActionResult Index() => ShowPage(null);

    [HttpPost]
    [Authorize(Policy = Policies.ManageSystemSettings)]
    public async Task<IActionResult> Save(CancellationToken ct)
    {
        var values = SettingCatalogue.All.Where(d => d.Group == SettingCatalogue.EmployeeApiGroup)
            .ToDictionary(d => d.Key, d => (string?)Request.Form[d.Key].FirstOrDefault());
        var result = await api.SaveAsync(values, ct);
        if (result.Succeeded) Success("Employee API settings saved. Use \"Pull employees\" to try them.");
        else Fail(result);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>2 Dec 2026: removes the saved API key.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.ManageSystemSettings)]
    public async Task<IActionResult> ClearKey(CancellationToken ct)
    {
        var result = await api.ClearKeyAsync(ct);
        if (result.Succeeded) Success("The API key has been removed.");
        else Fail(result);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>2 Dec 2026: tries the saved key in the common places and keeps the one the API accepts.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.ManageSystemSettings)]
    public async Task<IActionResult> Detect(CancellationToken ct)
    {
        var r = await api.DetectAsync(ct);
        if (r.Error is not null) Error(r.Error);
        else if (r.Found is { } place)
        {
            var where = place.StartsWith('?') ? $"in the address as \"{place[1..]}\"" : $"in the \"{place}\" header";
            var status = r.Attempts[^1].Status;
            Success(status is >= 200 and < 300
                ? $"Found it: the API accepts the key {where}. This is now saved. Use \"Pull employees\"."
                : $"Found it: the API accepts the key {where} (saved). But this URL answered {status}: it is probably not the employee list. " +
                  "Enter the full address of the employee list (e.g. .../api/employees, as given by whoever runs the datahub) and save.");
        }
        else
            Error("The API refused the key in every common place (" + string.Join(", ", r.Attempts.Select(a => $"{a.Place}: {a.Status?.ToString() ?? "no answer"}")) +
                  "). The key itself is probably wrong, or the API wants it in a way GRSMS does not know: please ask whoever gave you the key.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Pull(CancellationToken ct) => ShowPage(await api.PullAsync(ct));

    private IActionResult ShowPage(EmployeeApiResult? result)
    {
        ViewBag.CanManage = api.CanManage;
        ViewBag.Result = result;
        return View("Index", api.GetFields());
    }
}
