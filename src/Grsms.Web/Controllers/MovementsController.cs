using Grsms.Application.Common;
using Grsms.Application.Employees;
using Grsms.Application.Organization;
using Grsms.Application.Users;
using Grsms.Domain.Employees;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace Grsms.Web.Controllers;

/// <summary>
/// Phase 31 (30 November 2026, docs/43): employee movements: the list, raising one from an employee's record, the approval
/// page (Head of Department, HR Manager, Managing Director) and the letter. Thin: every rule is in <see cref="MovementService"/>,
/// so the pages are open to any member of staff and show only what each person may see.
/// </summary>
[Authorize(Policy = Policies.MovementsPages)] // 1 Dec 2026: only once the Super Admin switches Movements on
public class MovementsController(MovementService movements, GradeService grades, IDepartmentService departments, ISiteService sites, IUserDirectory users)
    : AppController
{
    /// <param name="filter">Tab "waiting", "open", "done" or "all"; department; type.</param>
    public async Task<IActionResult> Index([FromQuery] MovementFilter filter, CancellationToken ct)
    {
        if (filter.Tab is not ("waiting" or "open" or "done" or "all")) filter.Tab = (await movements.MyWorkAsync(ct)).Count > 0 ? "waiting" : "open";
        ViewBag.Filter = filter;
        await LoadFilterListsAsync(null, filter.DepartmentId, ct);
        return View(await movements.SearchAsync(filter, ct));
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var model = await movements.GetAsync(id, ct);
        return model is null ? NotFound() : View(model);
    }

    public async Task<IActionResult> Raise(int employeeId, MovementType? type, CancellationToken ct)
    {
        var form = await movements.GetRaiseFormAsync(employeeId, type, ct);
        if (form is null) return NotFound();
        return await RaiseViewAsync(form, ct);
    }

    [HttpPost]
    public async Task<IActionResult> Raise(int employeeId, MovementForm form, CancellationToken ct)
    {
        form.EmployeeId = employeeId;
        if (ModelState.IsValid)
        {
            var result = await movements.RaiseAsync(form, ct);
            if (result.Succeeded)
            {
                Success("Movement raised and sent for approval.");
                return RedirectToAction(nameof(Details), new { id = result.Value });
            }
            AddErrors(result);
        }
        return await RaiseViewAsync(form, ct);
    }

    [HttpPost]
    public Task<IActionResult> Approve(int id, string? comments, CancellationToken ct) =>
        Act(id, () => movements.ApproveAsync(id, comments, ct), "Approved.");

    [HttpPost]
    public Task<IActionResult> Reject(int id, string? reason, CancellationToken ct) =>
        Act(id, () => movements.RejectAsync(id, reason, ct), "Rejected. Whoever raised it has been told.");

    [HttpPost]
    public Task<IActionResult> Cancel(int id, string? reason, CancellationToken ct) =>
        Act(id, () => movements.CancelAsync(id, reason, ct), "Cancelled.");

    /// <summary>The letter (printable; "Save as PDF" from the print dialog).</summary>
    public async Task<IActionResult> Letter(int id, CancellationToken ct)
    {
        var model = await movements.GetLetterAsync(id, ct);
        if (model is null) return NotFound();
        ViewBag.BackUrl = Url.Action(nameof(Details), new { id });
        return View("~/Views/Probation/Letter.cshtml", model);
    }

    private async Task<IActionResult> RaiseViewAsync(MovementForm form, CancellationToken ct)
    {
        var context = await movements.RaiseContextAsync(form.EmployeeId, ct);
        if (context is null) return NotFound();
        ViewBag.Employee = context;
        ViewBag.DepartmentList = new SelectList(await departments.GetGroupedLookupAsync(includeInactive: false, ct),
            nameof(GroupedLookupItem.Value), nameof(GroupedLookupItem.Text), null, nameof(GroupedLookupItem.Group));
        ViewBag.SiteList = new SelectList(await sites.GetActiveLookupAsync(ct), nameof(LookupItem.Value), nameof(LookupItem.Text));
        var gradeItems = (await grades.GetActiveLookupAsync(ct)).ToList();
        if (form.ToGradeId is { } gid && gradeItems.All(g => g.Value != gid.ToString()) && await grades.GetForEditAsync(gid, ct) is { } old)
            gradeItems.Add(new LookupItem(gid.ToString(), $"{old.Code}: {old.Name} (inactive)"));
        ViewBag.GradeList = new SelectList(gradeItems, nameof(LookupItem.Value), nameof(LookupItem.Text));
        ViewBag.StaffList = new SelectList(await users.GetActiveStaffAsync(null, ct), nameof(LookupItem.Value), nameof(LookupItem.Text));
        return View("Raise", form);
    }

    private Task<IActionResult> Act(int id, Func<Task<Result>> action, string successMessage) =>
        RunAsync(action, successMessage, () => RedirectToAction(nameof(Details), new { id }));
}
