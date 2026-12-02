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

    /// <summary>
    /// 2 Dec 2026: "Test the API key", with the values on the form (a key typed in, or the saved one). Nothing is saved; the
    /// typed key is never sent back to the page.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Policies.ManageSystemSettings)]
    public async Task<IActionResult> Test(CancellationToken ct)
    {
        var r = await api.TestKeyAsync(Request.Form[SettingCatalogue.EmployeeApiUrl].FirstOrDefault(),
            Request.Form[SettingCatalogue.EmployeeApiKey].FirstOrDefault(), Request.Form[SettingCatalogue.EmployeeApiKeyHeader].FirstOrDefault(), ct);
        return ShowPage(null, r);
    }

    [HttpPost]
    public async Task<IActionResult> Pull(CancellationToken ct) => ShowPage(await api.PullAsync(ct));

    private IActionResult ShowPage(EmployeeApiResult? result, EmployeeApiService.KeyTestResult? test = null)
    {
        ViewBag.CanManage = api.CanManage;
        ViewBag.Result = result;
        ViewBag.KeyTest = test;
        return View("Index", api.GetFields());
    }
}
