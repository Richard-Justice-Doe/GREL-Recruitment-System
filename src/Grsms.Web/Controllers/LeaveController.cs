using System.Globalization;
using System.Text;
using Grsms.Application.Common;
using Grsms.Application.Leave;
using Grsms.Application.Organization;
using Grsms.Application.Users;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace Grsms.Web.Controllers;

/// <summary>
/// Phase 30 (1 December 2026, docs/45): leave. "My leave" (balances, requests, apply) for every employee; the team list,
/// approvals, "who's away" calendar and, for HR, balances, adjustments, recording leave and recall. Thin: every rule is in
/// <see cref="LeaveService"/>. Only once the Super Admin switches Leave on.
/// </summary>
[Authorize(Policy = Policies.LeavePages)]
public class LeaveController(LeaveService leave, IDepartmentService departments, IUserDirectory users) : AppController
{
    // ------------------------------------------------------------------ My leave

    public async Task<IActionResult> Mine(int? year, CancellationToken ct)
    {
        var model = await leave.MineAsync(year, ct);
        if (model is null)
        {
            Error("You have no employee record, so there is no leave to show. Please contact HR.");
            return RedirectToAction("Index", "Home");
        }
        return View(model);
    }

    /// <param name="employeeId">HR recording leave for someone (empty = for myself).</param>
    public async Task<IActionResult> Apply(int? employeeId, CancellationToken ct)
    {
        var form = new LeaveForm { EmployeeId = employeeId, StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1) };
        form.EndDate = form.StartDate;
        return await ApplyViewAsync(form, ct);
    }

    [HttpPost]
    public async Task<IActionResult> Apply(LeaveForm form, IFormFile? document, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            await using var stream = document is { Length: > 0 } ? document.OpenReadStream() : null;
            var result = await leave.ApplyAsync(form, stream, document?.FileName, ct);
            if (result.Succeeded)
            {
                Success(form.EmployeeId is null ? "Leave request sent for approval." : "Leave recorded.");
                return RedirectToAction(nameof(Details), new { id = result.Value });
            }
            AddErrors(result);
        }
        return await ApplyViewAsync(form, ct);
    }

    /// <summary>Working days between two dates, for the form (leave.js).</summary>
    public async Task<IActionResult> CountDays(DateOnly start, DateOnly end, CancellationToken ct) =>
        Json(new { days = await leave.CountDaysAsync(start, end, ct) });

    private async Task<IActionResult> ApplyViewAsync(LeaveForm form, CancellationToken ct)
    {
        var e = await leave.FormEmployeeAsync(form.EmployeeId, ct);
        if (e is null)
        {
            if (form.EmployeeId is null)
            {
                Error("You have no employee record, so you cannot apply for leave. Please contact HR.");
                return RedirectToAction("Index", "Home");
            }
            return NotFound();
        }
        ViewBag.ForOther = form.EmployeeId is not null && (await leave.MeAsEmployeeAsync(ct))?.Id != e.Id;
        ViewBag.EmployeeName = await leave.NameOfAsync(e, ct);
        ViewBag.Types = await leave.TypeOptionsAsync(e, (form.StartDate ?? DateOnly.FromDateTime(DateTime.UtcNow)).Year, ct);
        ViewBag.StaffList = new SelectList((await users.GetActiveStaffAsync(null, ct)).Where(s => s.Value != e.UserId), nameof(LookupItem.Value), nameof(LookupItem.Text));
        return View("Apply", form);
    }

    // ------------------------------------------------------------------ Team and HR

    public async Task<IActionResult> Index([FromQuery] LeaveFilter filter, CancellationToken ct)
    {
        if (!await leave.MayUseTeamPagesAsync(ct)) return RedirectToAction(nameof(Mine));
        if (filter.Tab is not ("waiting" or "pending" or "upcoming" or "all")) filter.Tab = (await leave.MyWorkAsync(ct)).Count > 0 ? "waiting" : "upcoming";
        ViewBag.Filter = filter;
        ViewBag.MayManage = leave.MayManage;
        ViewBag.DepartmentList = new SelectList(await departments.GetGroupedLookupAsync(includeInactive: true, ct),
            nameof(GroupedLookupItem.Value), nameof(GroupedLookupItem.Text), filter.DepartmentId, nameof(GroupedLookupItem.Group));
        if (leave.MayManage) ViewBag.EmployeeList = new SelectList(await leave.EmployeeChoicesAsync(ct), nameof(LookupItem.Value), nameof(LookupItem.Text));
        return View(await leave.SearchAsync(filter, ct));
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var model = await leave.GetAsync(id, ct);
        return model is null ? NotFound() : View(model);
    }

    public async Task<IActionResult> Document(int id, string? view, CancellationToken ct) =>
        await ServeFileAsync(await leave.OpenDocumentAsync(id, ct), view, ct);

    public async Task<IActionResult> Calendar(int? year, int? month, int? departmentId, CancellationToken ct)
    {
        if (!await leave.MayUseTeamPagesAsync(ct)) return RedirectToAction(nameof(Mine));
        var today = DateTime.UtcNow;
        var y = year is >= 2000 and <= 2100 ? year.Value : today.Year;
        var m = month is >= 1 and <= 12 ? month.Value : today.Month;
        ViewBag.DepartmentList = new SelectList(await departments.GetGroupedLookupAsync(includeInactive: true, ct),
            nameof(GroupedLookupItem.Value), nameof(GroupedLookupItem.Text), departmentId, nameof(GroupedLookupItem.Group));
        ViewBag.DepartmentId = departmentId;
        return View(await leave.CalendarAsync(y, m, departmentId, ct));
    }

    [HttpPost]
    public Task<IActionResult> Approve(int id, string? comments, CancellationToken ct) => Act(id, () => leave.ApproveAsync(id, comments, ct), "Approved.");

    [HttpPost]
    public Task<IActionResult> Reject(int id, string? reason, CancellationToken ct) => Act(id, () => leave.RejectAsync(id, reason, ct), "Not approved. The employee has been told.");

    [HttpPost]
    public Task<IActionResult> Cancel(int id, string? reason, CancellationToken ct) => Act(id, () => leave.CancelAsync(id, reason, ct), "Leave cancelled.");

    [HttpPost]
    public Task<IActionResult> Recall(int id, DateOnly? backOn, string? reason, CancellationToken ct) =>
        Act(id, () => leave.RecallAsync(id, backOn, reason, ct), "Recalled. The days not taken are back in the balance.");

    // ------------------------------------------------------------------ HR: balances

    public async Task<IActionResult> Balances(int? typeId, int? year, int? departmentId, string? format, CancellationToken ct)
    {
        if (!leave.MayManage) return Forbid();
        var setupTypes = await leave.TypeOptionsForHrAsync(ct);
        var t = typeId ?? setupTypes.FirstOrDefault()?.Id ?? 0;
        var y = year ?? DateTime.UtcNow.Year;
        var rows = await leave.AllBalancesAsync(t, y, departmentId, ct);
        if (format == "csv")
        {
            var csv = new StringBuilder("Employee,Staff number,Department,Grade,Leave type,Year,Entitled,Carried forward,Adjusted,Taken,Booked,Available\r\n");
            string C(string? s) => $"\"{(s ?? "").Replace("\"", "\"\"")}\"";
            string N(decimal d) => d.ToString("0.#", CultureInfo.InvariantCulture);
            foreach (var r in rows)
                csv.Append($"{C(r.EmployeeName)},{C(r.EmployeeNumber)},{C(r.DepartmentName)},{C(r.GradeName)},{C(r.Balance.TypeName)},{y}," +
                           $"{N(r.Balance.Entitled)},{N(r.Balance.CarriedForward)},{N(r.Balance.Adjusted)},{N(r.Balance.Taken)},{N(r.Balance.Booked)},{N(r.Balance.Available)}\r\n");
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv", $"grsms-leave-balances-{y}.csv");
        }
        ViewBag.TypeList = new SelectList(setupTypes, "Id", "Name", t);
        ViewBag.TypeId = t;
        ViewBag.Year = y;
        ViewBag.DepartmentId = departmentId;
        ViewBag.DepartmentList = new SelectList(await departments.GetGroupedLookupAsync(includeInactive: true, ct),
            nameof(GroupedLookupItem.Value), nameof(GroupedLookupItem.Text), departmentId, nameof(GroupedLookupItem.Group));
        return View(rows);
    }

    [HttpPost]
    public async Task<IActionResult> Adjust(int employeeId, int typeId, int year, decimal days, string? note, CancellationToken ct)
    {
        var result = await leave.AdjustAsync(employeeId, typeId, year, days, note, ct);
        if (result.Succeeded) Success("Balance adjusted.");
        else Fail(result);
        return RedirectToAction(nameof(Balances), new { typeId, year });
    }

    private Task<IActionResult> Act(int id, Func<Task<Result>> action, string successMessage) =>
        RunAsync(action, successMessage, () => RedirectToAction(nameof(Details), new { id }));
}
