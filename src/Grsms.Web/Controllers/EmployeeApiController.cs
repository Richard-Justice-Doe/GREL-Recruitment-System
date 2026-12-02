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
public class EmployeeApiController(EmployeeApiService api, Grsms.Application.Employees.EmployeeService employees,
    Grsms.Application.Organization.ISiteService siteList, Grsms.Application.Organization.IDivisionService divisionList) : AppController
{
    public Task<IActionResult> Index(CancellationToken ct) => ShowPageAsync(null, ct: ct);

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
        return await ShowPageAsync(null, r, ct: ct);
    }

    [HttpPost]
    public async Task<IActionResult> Pull(CancellationToken ct) => await ShowPageAsync(await api.PullAsync(ct), ct: ct);

    /// <summary>
    /// 2 Dec 2026: "Export to CSV". Pulls the list again and downloads it with the same columns as the preview table (opens in
    /// Excel). Nothing is saved in GRSMS. If the API fails, the page shows the error as for "Pull employees".
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var result = await api.PullAsync(ct);
        if (!result.Succeeded) return await ShowPageAsync(result, ct: ct);
        var csv = new System.Text.StringBuilder();
        csv.AppendLine(string.Join(",", result.Columns.Select(ReportsController.Cell)));
        foreach (var row in result.Rows) csv.AppendLine(string.Join(",", row.Select(ReportsController.Cell)));
        var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv.ToString())).ToArray(); // BOM: Excel reads the accents
        return File(bytes, "text/csv", $"grsms-employee-api-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    /// <summary>
    /// 2 Dec 2026: "Import into Employees" (Modules in use → "Import employees from the Employee API"). Pulls the list again and adds
    /// or updates the employees; the rules live in <see cref="Grsms.Application.Employees.EmployeeService.ImportFromApiAsync"/>.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Policies.ManageEmployees)]
    public async Task<IActionResult> Import(CancellationToken ct)
    {
        if (!employees.MayImportFromApi) return NotFound();
        var (records, error) = await api.ReadRecordsAsync(Grsms.Application.Employees.EmployeeService.MaxImportRows, ct);
        var result = error is not null ? Grsms.Application.Employees.EmployeeApiImportResult.Failed(error) : await employees.ImportFromApiAsync(records, ct);
        return await ShowPageAsync(null, import: result, ct: ct);
    }

    private async Task<IActionResult> ShowPageAsync(EmployeeApiResult? result, EmployeeApiService.KeyTestResult? test = null,
        Grsms.Application.Employees.EmployeeApiImportResult? import = null, CancellationToken ct = default)
    {
        ViewBag.CanManage = api.CanManage;
        ViewBag.Result = result;
        ViewBag.KeyTest = test;
        ViewBag.CanImport = employees.MayImportFromApi;
        ViewBag.Import = import;
        // 2 Dec 2026: the default site and the division for new departments are picked from lists.
        ViewBag.SiteOptions = await siteList.GetActiveLookupAsync(ct);
        ViewBag.DivisionOptions = await divisionList.GetActiveLookupAsync(ct);
        return View("Index", api.GetFields());
    }
}
