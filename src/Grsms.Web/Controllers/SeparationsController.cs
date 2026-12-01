using Grsms.Application.Common;
using Grsms.Application.Employees;
using Grsms.Application.Organization;
using Grsms.Domain.Employees;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace Grsms.Web.Controllers;

/// <summary>
/// Phase 33 (1 December 2026, docs/44): separations: the list, recording one from an employee's record, handing in one's own
/// resignation, the approval page, the exit checklist and the letter. Thin: every rule is in <see cref="SeparationService"/>.
/// Only once the Super Admin switches Separations on.
/// </summary>
[Authorize(Policy = Policies.SeparationsPages)]
public class SeparationsController(SeparationService separations, IDepartmentService departments) : AppController
{
    /// <param name="filter">Tab "waiting", "open", "done" or "all"; department; type.</param>
    public async Task<IActionResult> Index([FromQuery] SeparationFilter filter, CancellationToken ct)
    {
        if (!separations.MayUse) return Forbid();
        if (filter.Tab is not ("waiting" or "open" or "done" or "all")) filter.Tab = (await separations.MyWorkAsync(ct)).Count > 0 ? "waiting" : "open";
        ViewBag.Filter = filter;
        ViewBag.DepartmentList = new SelectList(await departments.GetGroupedLookupAsync(includeInactive: true, ct),
            nameof(GroupedLookupItem.Value), nameof(GroupedLookupItem.Text), filter.DepartmentId, nameof(GroupedLookupItem.Group));
        return View(await separations.SearchAsync(filter, ct));
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var model = await separations.GetAsync(id, ct);
        return model is null ? NotFound() : View(model);
    }

    /// <summary>The employee's own resignation (linked from their Profile).</summary>
    public async Task<IActionResult> Resign(CancellationToken ct) =>
        await separations.MyEmployeeIdForResignationAsync(ct) is { } id ? RedirectToAction(nameof(Raise), new { employeeId = id }) : NotFound();

    public async Task<IActionResult> Raise(int employeeId, SeparationType? type, CancellationToken ct)
    {
        var form = await separations.GetRaiseFormAsync(employeeId, type, ct);
        return form is null ? NotFound() : await RaiseViewAsync(form, ct);
    }

    [HttpPost]
    public async Task<IActionResult> Raise(int employeeId, SeparationForm form, CancellationToken ct)
    {
        form.EmployeeId = employeeId;
        if (ModelState.IsValid)
        {
            var result = await separations.RaiseAsync(form, ct);
            if (result.Succeeded)
            {
                Success("Sent for approval.");
                return RedirectToAction(nameof(Details), new { id = result.Value });
            }
            AddErrors(result);
        }
        return await RaiseViewAsync(form, ct);
    }

    [HttpPost]
    public Task<IActionResult> Approve(int id, string? comments, CancellationToken ct) =>
        Act(id, () => separations.ApproveAsync(id, comments, ct), "Approved.");

    [HttpPost]
    public Task<IActionResult> Reject(int id, string? reason, CancellationToken ct) =>
        Act(id, () => separations.RejectAsync(id, reason, ct), "Rejected. Whoever recorded it has been told.");

    [HttpPost]
    public Task<IActionResult> Cancel(int id, string? reason, CancellationToken ct) =>
        Act(id, () => separations.CancelAsync(id, reason, ct), "Done.");

    [HttpPost]
    public Task<IActionResult> Tick(int id, int itemId, bool done, string? note, CancellationToken ct) =>
        Act(id, () => separations.TickAsync(id, itemId, done, note, ct), "Exit checklist updated.");

    [HttpPost]
    public Task<IActionResult> Rehire(int id, string? eligible, CancellationToken ct) =>
        Act(id, () => separations.SetRehireAsync(id, eligible switch { "yes" => true, "no" => false, _ => null }, ct), "Saved.");

    /// <summary>The letter (printable; "Save as PDF" from the print dialog).</summary>
    public async Task<IActionResult> Letter(int id, CancellationToken ct)
    {
        var model = await separations.GetLetterAsync(id, ct);
        if (model is null) return NotFound();
        ViewBag.BackUrl = Url.Action(nameof(Details), new { id });
        return View("~/Views/Probation/Letter.cshtml", model);
    }

    private async Task<IActionResult> RaiseViewAsync(SeparationForm form, CancellationToken ct)
    {
        var context = await separations.RaiseContextAsync(form.EmployeeId, ct);
        if (context is null) return NotFound();
        ViewBag.Employee = context;
        return View("Raise", form);
    }

    private Task<IActionResult> Act(int id, Func<Task<Result>> action, string successMessage) =>
        RunAsync(action, successMessage, () => RedirectToAction(nameof(Details), new { id }));
}
