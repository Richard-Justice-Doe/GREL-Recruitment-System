using Grsms.Application.Leave;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Grsms.Web.Controllers;

/// <summary>Phase 30 (docs/45): Leave setup: leave types, annual leave days per grade and public holidays ("Set up leave").</summary>
[Authorize(Policy = Policies.LeavePages)]
public class LeaveSetupController(LeaveSetupService setup) : AppController
{
    public async Task<IActionResult> Index(int? year, CancellationToken ct)
    {
        var model = await setup.GetAsync(year, ct);
        return model is null ? Forbid() : View(model);
    }

    [HttpPost]
    public async Task<IActionResult> SaveType(LeaveTypeForm form, CancellationToken ct)
    {
        var result = await setup.SaveTypeAsync(form, ct);
        if (result.Succeeded) Success($"{form.Name} saved.");
        else Fail(result);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Days per grade: fields named "grade-{id}" (empty = the type's own days).</summary>
    [HttpPost]
    public async Task<IActionResult> SaveGradeDays(int typeId, CancellationToken ct)
    {
        var days = new Dictionary<int, decimal?>();
        foreach (var (key, value) in Request.Form)
            if (key.StartsWith("grade-") && int.TryParse(key[6..], out var gradeId))
                days[gradeId] = decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        var result = await setup.SaveGradeDaysAsync(typeId, days, ct);
        if (result.Succeeded) Success("Days per grade saved. They apply to balances opened from now on.");
        else Fail(result);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> AddHoliday(DateOnly? date, string? name, CancellationToken ct)
    {
        var result = await setup.AddHolidayAsync(date, name, ct);
        if (result.Succeeded) Success("Public holiday added.");
        else Fail(result);
        return RedirectToAction(nameof(Index), new { year = date?.Year });
    }

    [HttpPost]
    public async Task<IActionResult> RemoveHoliday(int id, int? year, CancellationToken ct)
    {
        var result = await setup.RemoveHolidayAsync(id, ct);
        if (result.Succeeded) Success("Public holiday removed.");
        else Fail(result);
        return RedirectToAction(nameof(Index), new { year });
    }
}
