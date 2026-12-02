using System.Globalization;
using System.Net;
using Grsms.Application.Common;
using Grsms.Application.Common.Interfaces;
using Grsms.Application.Documents;
using Grsms.Application.Employees;
using Grsms.Application.Notifications;
using Grsms.Application.Organization;
using Grsms.Application.Users;
using Grsms.Domain.Documents;
using Grsms.Domain.Employees;
using Grsms.Domain.Leave;
using Grsms.Domain.Organization;
using Grsms.Domain.Security;
using Grsms.Domain.Settings;
using Microsoft.Extensions.Logging;
using static Grsms.Application.Common.Text;

namespace Grsms.Application.Leave;

/// <summary>
/// Phase 30 (1 December 2026, docs/45): leave requests, approvals, balances, recall, the "who's away" calendar and reminders.
/// The rules of a request are in <see cref="LeaveWorkflow"/>.
///
/// WHO MAY DO WHAT (checked here, on the server):
///   * Apply   : any employee with an employee record, for themselves. HR ("Manage leave") records leave for others (approved at once).
///   * Decide  : stage 1 the line manager (the Head of Department when there is none), stage 2 HR ("Manage leave"). Nobody decides
///               their own leave, or both stages of the same request.
///   * Cancel  : the employee (or HR) until the leave starts. Recall: HR, while the approved leave is running.
///   * See     : HR every request; line managers and Heads of Department their people's; everyone their own.
/// Working days are Monday to Friday minus public holidays; a request stays within one leave year (the calendar year).
/// Switched on by the Super Admin (Modules in use).
/// </summary>
public class LeaveService(
    IRepository<LeaveRequest> requests,
    IRepository<LeaveRequestAction> steps,
    IRepository<LeaveType> types,
    IRepository<LeaveBalance> balances,
    LeaveEntitlements entitlements,
    IRepository<EmployeeAssignment> assignments,
    IRepository<PublicHoliday> holidays,
    IRepository<Employee> employees,
    IRepository<Department> departments,
    IRepository<Grade> grades,
    IUserDirectory users,
    INumberGenerator numbers,
    IUnitOfWork unitOfWork,
    ICurrentUserService me,
    AccessScope scope,
    WorkflowMailer mailer,
    IAppLinks links,
    AttachmentService files,
    INotificationCenter notifications,
    Settings.ISettingsStore settings,
    ILogger<LeaveService> logger)
{
    private const string ConflictMessage = "Someone else updated this leave request at the same moment. Please reload the page and try again.";
    private static readonly CultureInfo Gb = CultureInfo.GetCultureInfo("en-GB");
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>Employees may apply for leave that started at most this many days ago (e.g. sick leave reported late).</summary>
    public const int MaxDaysBack = 7;

    /// <summary>A request waiting this many days with its approver is chased once.</summary>
    public const int NudgeAfterDays = 3;

    public static readonly IReadOnlyList<string> DocumentTypes = [".pdf", ".jpg", ".jpeg", ".png"];

    /// <summary>The Super Admin's switch (System settings → Modules in use).</summary>
    public bool IsOn => settings.GetBool(SettingCatalogue.LeaveModule);
    public bool MayManage => IsOn && me.HasPermission(Permissions.ManageLeave);

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string D(DateOnly d) => d.ToString("d MMM yyyy", Gb);

    // ===================================================================== Who I am, and whom I manage

    /// <summary>My employee record (current staff only), or null.</summary>
    public async Task<Employee?> MeAsEmployeeAsync(CancellationToken ct = default) =>
        !IsOn || me.UserId is not { } uid ? null
            : (await employees.ListAsync(e => e.UserId == uid && e.Status != EmployeeStatus.Separated, ct)).FirstOrDefault();

    /// <summary>Whether the Leave page (team requests, calendar) is of any use to me: HR, or someone who approves leave.</summary>
    public async Task<bool> MayUseTeamPagesAsync(CancellationToken ct = default)
    {
        if (!IsOn || me.UserId is not { } uid) return false;
        if (MayManage) return true;
        if ((await scope.HodDepartmentIdsAsync(ct)).Count > 0) return true;
        return await employees.AnyAsync(e => e.ReportsToUserId == uid && e.Status != EmployeeStatus.Separated, ct);
    }

    /// <summary>HR: the current employees to record leave for ("Name · number"), not including myself.</summary>
    public async Task<IReadOnlyList<LookupItem>> EmployeeChoicesAsync(CancellationToken ct = default)
    {
        if (!MayManage) return [];
        var staff = await employees.ListAsync(e => e.Status != EmployeeStatus.Separated && e.UserId != me.UserId, ct);
        var names = await users.GetDisplayNamesAsync(staff.Select(e => e.UserId), ct);
        return staff.Select(e => new LookupItem(e.Id.ToString(), $"{names.GetValueOrDefault(e.UserId, e.EmployeeNumber)} · {e.EmployeeNumber}"))
            .OrderBy(x => x.Text).ToList();
    }

    /// <summary>The employee a form is for: myself, or (HR) the chosen employee.</summary>
    public async Task<Employee?> FormEmployeeAsync(int? employeeId, CancellationToken ct = default)
    {
        var mine = await MeAsEmployeeAsync(ct);
        if (employeeId is not { } id || mine?.Id == id) return mine;
        return MayManage && await employees.GetByIdAsync(id, ct) is { Status: not EmployeeStatus.Separated } e ? e : null;
    }

    public async Task<string> NameOfAsync(Employee e, CancellationToken ct = default) =>
        (await users.GetDisplayNamesAsync([e.UserId], ct)).GetValueOrDefault(e.UserId, e.EmployeeNumber);

    /// <summary>The stage-1 approver of an employee: their line manager, or the Head of their department. Null when none (or themself).</summary>
    private async Task<string?> ManagerOfAsync(Employee e, CancellationToken ct)
    {
        // A line manager or Head who has left (account switched off) is skipped: the request must never wait for nobody.
        foreach (var candidate in new[] { e.ReportsToUserId, (await departments.GetByIdAsync(e.DepartmentId, ct))?.HeadOfDepartmentUserId })
            if (candidate is not null && candidate != e.UserId && await users.IsActiveStaffAsync(candidate, ct)) return candidate;
        return null;
    }

    private async Task<Func<LeaveRequest, bool>> VisibleAsync(CancellationToken ct)
    {
        if (me.UserId is not { } uid || !IsOn) return _ => false;
        if (MayManage) return _ => true;
        var hodDepts = await scope.HodDepartmentIdsAsync(ct);
        var reports = (await employees.ListAsync(e => e.ReportsToUserId == uid, ct)).Select(e => e.Id).ToHashSet();
        return r => r.EmployeeUserId == uid || r.ManagerUserId == uid || hodDepts.Contains(r.DepartmentId) || reports.Contains(r.EmployeeId);
    }

    // ===================================================================== Holidays and days

    private async Task<HashSet<DateOnly>> HolidaysAsync(int fromYear, int toYear, CancellationToken ct)
    {
        var from = new DateOnly(fromYear, 1, 1);
        var to = new DateOnly(toYear, 12, 31);
        return (await holidays.ListAsync(h => h.Date >= from && h.Date <= to, ct)).Select(h => h.Date).ToHashSet();
    }

    /// <summary>Working days between two dates (for the form's live count).</summary>
    public async Task<int> CountDaysAsync(DateOnly start, DateOnly end, CancellationToken ct = default) =>
        end < start ? 0 : LeaveWorkflow.WorkingDays(start, end, await HolidaysAsync(start.Year, end.Year, ct));

    // ===================================================================== Balances

    /// <summary>
    /// The days a type gives this employee in a year: by grade for annual leave (when set for the grade), pro rata when the grade
    /// changed during the year (docs/46 §3.3); else the type's days.
    /// </summary>
    private Task<decimal> EntitlementAsync(LeaveType t, Employee e, int year, CancellationToken ct) => entitlements.EntitledAsync(t, e, year, ct);

    /// <summary>
    /// The balance row of a year, created when first needed (saved at once): the entitlement, plus what was left of the year before
    /// (only when that year has a row: years before GRSMS carry nothing; HR enters opening balances as adjustments).
    /// </summary>
    private async Task<LeaveBalance> BalanceRowAsync(Employee e, LeaveType t, int year, CancellationToken ct)
    {
        if ((await balances.ListAsync(b => b.EmployeeId == e.Id && b.LeaveTypeId == t.Id && b.Year == year, ct)).FirstOrDefault() is { } found) return found;
        decimal carry = 0;
        if (t.MaxCarryForwardDays > 0 && (await balances.ListAsync(b => b.EmployeeId == e.Id && b.LeaveTypeId == t.Id && b.Year == year - 1, ct)).FirstOrDefault() is { } prev)
        {
            var used = await UsedAsync(e.Id, t.Id, year - 1, null, ct);
            carry = Math.Clamp(prev.Entitled + prev.CarriedForward + prev.Adjusted - used.Taken - used.Booked, 0, t.MaxCarryForwardDays);
        }
        var row = new LeaveBalance { EmployeeId = e.Id, LeaveTypeId = t.Id, Year = year, Entitled = await EntitlementAsync(t, e, year, ct), CarriedForward = carry };
        balances.Add(row);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) // someone else created it at the same moment
            return (await balances.ListAsync(b => b.EmployeeId == e.Id && b.LeaveTypeId == t.Id && b.Year == year, ct)).First();
        return row;
    }

    /// <summary>Days taken (approved or recalled) and booked (pending) of a type in a year, leaving out one request.</summary>
    private async Task<(decimal Taken, decimal Booked)> UsedAsync(int employeeId, int typeId, int year, int? exceptId, CancellationToken ct)
    {
        var list = await requests.ListAsync(r => r.EmployeeId == employeeId && r.LeaveTypeId == typeId && r.StartDate.Year == year && r.Id != (exceptId ?? 0), ct);
        return (list.Where(r => r.Status is LeaveStatus.Approved or LeaveStatus.Recalled).Sum(r => r.Days),
                list.Where(r => LeaveWorkflow.IsPending(r.Status)).Sum(r => r.Days));
    }

    private async Task<LeaveBalanceDto> BalanceAsync(Employee e, LeaveType t, int year, int? exceptId, CancellationToken ct)
    {
        var used = await UsedAsync(e.Id, t.Id, year, exceptId, ct);
        if (!t.HasBalance) return new(t.Id, t.Name, false, t.Paid, 0, 0, 0, null, used.Taken, used.Booked, 0);
        var b = await BalanceRowAsync(e, t, year, ct);
        return new(t.Id, t.Name, true, t.Paid, b.Entitled, b.CarriedForward, b.Adjusted, b.AdjustmentNote, used.Taken, used.Booked,
            b.Entitled + b.CarriedForward + b.Adjusted - used.Taken - used.Booked);
    }

    /// <summary>All active types' balances of one employee for a year.</summary>
    public async Task<IReadOnlyList<LeaveBalanceDto>> BalancesAsync(Employee e, int year, CancellationToken ct = default)
    {
        var list = new List<LeaveBalanceDto>();
        foreach (var t in (await types.ListAsync(t => t.IsActive, ct)).OrderBy(t => t.SortOrder))
            list.Add(await BalanceAsync(e, t, year, null, ct));
        return list;
    }

    /// <summary>The types to choose from on the form, with what is left of each this year.</summary>
    public async Task<IReadOnlyList<LeaveTypeOption>> TypeOptionsAsync(Employee e, int year, CancellationToken ct = default) =>
        (await BalancesAsync(e, year, ct)).Join(await types.ListAsync(t => t.IsActive, ct), b => b.LeaveTypeId, t => t.Id,
            (b, t) => new LeaveTypeOption(t.Id, t.Name, t.HasBalance, t.HasBalance ? b.Available : null, t.DocumentAfterDays, t.Paid)).ToList();

    /// <summary>
    /// The Leave tab of an employee's record: this year's balances and their latest requests, for HR, the employee's line
    /// manager or Head of Department, and the employee themself. Null when Leave is off or the viewer may not see it.
    /// </summary>
    public async Task<MyLeaveDto?> ForEmployeeAsync(int employeeId, CancellationToken ct = default)
    {
        if (!IsOn || me.UserId is not { } uid || await employees.GetByIdAsync(employeeId, ct) is not { } e) return null;
        var may = MayManage || e.UserId == uid || e.ReportsToUserId == uid || (await scope.HodDepartmentIdsAsync(ct)).Contains(e.DepartmentId);
        if (!may) return null;
        var latest = (await requests.ListAsync(r => r.EmployeeId == e.Id, ct)).OrderByDescending(r => r.StartDate).Take(10);
        return new MyLeaveDto(e.Id, Today.Year, e.Status == EmployeeStatus.Separated ? [] : await BalancesAsync(e, Today.Year, ct), await RowsAsync(latest, [], ct));
    }

    /// <summary>HR's balances page: the active types that have a balance.</summary>
    public async Task<IReadOnlyList<LeaveType>> TypeOptionsForHrAsync(CancellationToken ct = default) =>
        MayManage ? (await types.ListAsync(t => t.IsActive && t.HasBalance, ct)).OrderBy(t => t.SortOrder).ToList() : [];

    /// <summary>My leave page: my balances for the year and my requests.</summary>
    public async Task<MyLeaveDto?> MineAsync(int? year, CancellationToken ct = default)
    {
        if (await MeAsEmployeeAsync(ct) is not { } e) return null;
        var y = year ?? Today.Year;
        var mine = await requests.ListAsync(r => r.EmployeeId == e.Id, ct);
        return new MyLeaveDto(e.Id, y, await BalancesAsync(e, y, ct), await RowsAsync(mine.OrderByDescending(r => r.StartDate), [], ct));
    }

    /// <summary>HR: everyone's balance of one type for a year (current staff), for the balances page and its CSV.</summary>
    public async Task<IReadOnlyList<LeaveBalanceRowDto>> AllBalancesAsync(int typeId, int year, int? departmentId, CancellationToken ct = default)
    {
        if (!MayManage || await types.GetByIdAsync(typeId, ct) is not { } t) return [];
        var staff = await employees.ListAsync(e => e.Status != EmployeeStatus.Separated && (departmentId == null || e.DepartmentId == departmentId), ct);
        var names = await users.GetDisplayNamesAsync(staff.Select(e => e.UserId), ct);
        var deptNames = (await departments.ListAsync(ct: ct)).ToDictionary(d => d.Id, d => d.Name);
        var gradeNames = (await grades.ListAsync(ct: ct)).ToDictionary(g => g.Id, g => g.Code);

        // Everything in a few queries (500+ staff): this year's and last year's rows, the requests of both years, and the grade days.
        // Missing rows are created together and saved once, with the same rules as BalanceRowAsync.
        var ids = staff.Select(e => e.Id).ToHashSet();
        var rowsByEmployee = (await balances.ListAsync(b => b.LeaveTypeId == t.Id && (b.Year == year || b.Year == year - 1), ct))
            .Where(b => ids.Contains(b.EmployeeId)).ToLookup(b => (b.EmployeeId, b.Year));
        var reqs = (await requests.ListAsync(r => r.LeaveTypeId == t.Id && (r.StartDate.Year == year || r.StartDate.Year == year - 1), ct))
            .Where(r => ids.Contains(r.EmployeeId) && LeaveWorkflow.Counts(r.Status)).ToLookup(r => (r.EmployeeId, r.StartDate.Year));
        var byGrade = await entitlements.GradeDaysAsync(t, ct);
        var yearEnd = new DateOnly(year, 12, 31);
        var history = t.DaysByGrade // the job history, for the pro-rata days (docs/46 §3.3)
            ? (await assignments.ListAsync(a => a.EffectiveFrom <= yearEnd, ct)).Where(a => ids.Contains(a.EmployeeId)).ToLookup(a => a.EmployeeId)
            : Enumerable.Empty<EmployeeAssignment>().ToLookup(a => a.EmployeeId);
        (decimal Taken, decimal Booked) Used(int employeeId, int y) =>
            (reqs[(employeeId, y)].Where(r => !LeaveWorkflow.IsPending(r.Status)).Sum(r => r.Days), reqs[(employeeId, y)].Where(r => LeaveWorkflow.IsPending(r.Status)).Sum(r => r.Days));

        var current = new Dictionary<int, LeaveBalance>();
        var created = false;
        foreach (var e in staff)
        {
            if (!t.HasBalance) continue;
            if (rowsByEmployee[(e.Id, year)].FirstOrDefault() is { } found) { current[e.Id] = found; continue; }
            decimal carry = 0;
            if (t.MaxCarryForwardDays > 0 && rowsByEmployee[(e.Id, year - 1)].FirstOrDefault() is { } prev)
            {
                var (taken, booked) = Used(e.Id, year - 1);
                carry = Math.Clamp(prev.Entitled + prev.CarriedForward + prev.Adjusted - taken - booked, 0, t.MaxCarryForwardDays);
            }
            var entitled = LeaveEntitlements.Entitled(t, e, year, history[e.Id], byGrade);
            var row = new LeaveBalance { EmployeeId = e.Id, LeaveTypeId = t.Id, Year = year, Entitled = entitled, CarriedForward = carry };
            balances.Add(row);
            current[e.Id] = row;
            created = true;
        }
        if (created) await SaveAsync(ct);

        return staff.Select(e =>
        {
            var (taken, booked) = Used(e.Id, year);
            var b = current.GetValueOrDefault(e.Id);
            var dto = b is null
                ? new LeaveBalanceDto(t.Id, t.Name, false, t.Paid, 0, 0, 0, null, taken, booked, 0)
                : new LeaveBalanceDto(t.Id, t.Name, true, t.Paid, b.Entitled, b.CarriedForward, b.Adjusted, b.AdjustmentNote, taken, booked,
                    b.Entitled + b.CarriedForward + b.Adjusted - taken - booked);
            return new LeaveBalanceRowDto(e.Id, names.GetValueOrDefault(e.UserId, e.EmployeeNumber), e.EmployeeNumber, deptNames.GetValueOrDefault(e.DepartmentId, ""),
                e.GradeId is { } g ? gradeNames.GetValueOrDefault(g) : null, dto);
        }).OrderBy(r => r.DepartmentName).ThenBy(r => r.EmployeeName).ToList();
    }

    /// <summary>HR adjusts a balance (+ or - days, with a reason), e.g. the opening balance of someone hired before GRSMS.</summary>
    public async Task<Result> AdjustAsync(int employeeId, int typeId, int year, decimal days, string? note, CancellationToken ct = default)
    {
        if (!MayManage) return Result.Failure("Only HR adjusts leave balances.");
        if (await employees.GetByIdAsync(employeeId, ct) is not { } e || await types.GetByIdAsync(typeId, ct) is not { HasBalance: true } t)
            return Result.Failure("Employee or leave type not found (or the type has no balance).");
        if (e.UserId == me.UserId) return Result.Failure("You cannot adjust your own leave balance.");
        note = Clean(note);
        if (days == 0 || Math.Abs(days) > 366) return Result.Failure("Enter the days to add (or, with a minus sign, to take away).");
        if (note is null || note.Length < 5) return Result.Failure("Say why the balance is adjusted.");
        var b = await BalanceRowAsync(e, t, year, ct);
        b.Adjusted += days;
        b.AdjustmentNote = $"{(days > 0 ? "+" : "")}{days:0.#} on {D(Today)} by {scope.UserName}: {note}" + (b.AdjustmentNote is null ? "" : $" | {b.AdjustmentNote}");
        if (b.AdjustmentNote.Length > 1000) b.AdjustmentNote = b.AdjustmentNote[..997] + "...";
        b.Version = Guid.NewGuid();
        return await SaveAsync(ct);
    }

    // ===================================================================== Applying (and HR recording)

    /// <summary>Apply for my own leave, or (HR, with <see cref="LeaveForm.EmployeeId"/>) record leave for an employee.</summary>
    public async Task<Result<int>> ApplyAsync(LeaveForm form, Stream? document, string? documentName, CancellationToken ct = default)
    {
        if (!IsOn || me.UserId is null) return Result.Failure<int>("Leave is not switched on.");
        Employee? e;
        var forOther = form.EmployeeId is { } otherId && (await MeAsEmployeeAsync(ct))?.Id != otherId;
        if (forOther)
        {
            if (!MayManage) return Result.Failure<int>("Only HR records leave for someone else.");
            e = await employees.GetByIdAsync(form.EmployeeId!.Value, ct);
            if (e is null || e.Status == EmployeeStatus.Separated) return Result.Failure<int>("Employee not found.");
            if (e.UserId == me.UserId) forOther = false;
        }
        else e = await MeAsEmployeeAsync(ct);
        if (e is null) return Result.Failure<int>("You have no employee record, so you cannot apply for leave. Please contact HR.");

        var errors = new List<string>();
        var t = form.LeaveTypeId is { } tid ? await types.GetByIdAsync(tid, ct) : null;
        if (t is null || !t.IsActive) errors.Add("Choose the type of leave.");
        if (form.StartDate is not { } start || form.EndDate is not { } end) { errors.Add("Enter the first and last day."); return Result.Failure<int>([.. errors]); }
        if (end < start) errors.Add("The last day cannot be before the first day.");
        if (start.Year != end.Year) errors.Add("Leave must stay within one year: make two requests, one ending on 31 December.");
        if (!forOther && start < Today.AddDays(-MaxDaysBack)) errors.Add($"Leave can start at most {MaxDaysBack} days ago. For older leave, please ask HR.");
        if (start > Today.AddYears(1)) errors.Add("Leave can be booked at most a year ahead.");
        if (start < e.HireDate) errors.Add("The leave starts before the employee joined GREL.");
        var reason = Clean(form.Reason);
        if (reason?.Length > 1000) errors.Add("Keep the reason to 1000 characters.");
        var relief = Clean(form.ReliefUserId);
        if (relief is not null && (relief == e.UserId || !await users.IsActiveStaffAsync(relief, ct))) errors.Add("Choose another member of staff to cover the work.");
        if (errors.Count > 0) return Result.Failure<int>([.. errors]);

        var days = LeaveWorkflow.WorkingDays(start, end, await HolidaysAsync(start.Year, end.Year, ct));
        if (days == 0) return Result.Failure<int>("These dates are all weekends or public holidays: no leave is needed.");
        var overlap = (await requests.ListAsync(r => r.EmployeeId == e.Id && r.StartDate <= end && r.EndDate >= start, ct))
            .FirstOrDefault(r => LeaveWorkflow.Counts(r.Status));
        if (overlap is not null) return Result.Failure<int>($"These dates overlap {overlap.Number} ({D(overlap.StartDate)} to {D(overlap.EndDate)}).");
        if (t!.HasBalance && (await BalanceAsync(e, t, start.Year, null, ct)).Available is var left && days > left)
            return Result.Failure<int>($"Only {left:0.#} day(s) of {t.Name.ToLowerInvariant()} are left for {start.Year}; this request needs {days}.");
        if (t.DocumentAfterDays is { } after && days > after && document is null)
            return Result.Failure<int>(after == 0 ? $"Attach a supporting document for {t.Name.ToLowerInvariant()}."
                : $"{t.Name} of more than {after} day(s) needs a supporting document (e.g. a medical certificate).");

        var now = DateTime.UtcNow;
        var manager = forOther ? null : await ManagerOfAsync(e, ct);
        var r = new LeaveRequest
        {
            EmployeeId = e.Id, EmployeeUserId = e.UserId, EmployeeNumber = e.EmployeeNumber, DepartmentId = e.DepartmentId, LeaveTypeId = t.Id,
            StartDate = start, EndDate = end, Days = days, Reason = reason, ReliefUserId = relief, RaisedByUserId = me.UserId!,
            ManagerUserId = manager, StatusChangedAt = now,
            Status = forOther ? LeaveStatus.Approved : manager is not null ? LeaveStatus.ManagerApproval : LeaveStatus.HrApproval
        };
        r.EmployeeName = (await users.GetDisplayNamesAsync([e.UserId], ct)).GetValueOrDefault(e.UserId, e.EmployeeNumber);
        var n = await numbers.NextAsync($"LV-{now.Year}", ct);
        r.Number = $"LV-{now.Year}-{n:0000}";
        r.RecordStep(forOther ? LeaveAction.Recorded : LeaveAction.Applied, r.Status, me.UserId, scope.UserName, null, now);
        requests.Add(r);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return Result.Failure<int>([.. saved.Errors]);

        if (document is not null)
        {
            var added = await files.AddAsync(AttachmentOwners.LeaveRequest, r.Id, AttachmentCategory.LeaveDocument, documentName ?? "document", document, ct, DocumentTypes);
            if (added.Succeeded)
            {
                r.AttachmentId = added.Value;
                await SaveAsync(ct);
            }
            else
            {
                r.RecordStep(LeaveAction.Cancelled, LeaveStatus.Cancelled, me.UserId, scope.UserName, "The document could not be saved.", DateTime.UtcNow);
                await SaveAsync(ct);
                return Result.Failure<int>([.. added.Errors]);
            }
        }

        if (forOther) await AfterApprovalAsync(r, t, ct);
        else await TellApproverAsync(r, t, ct);
        return Result.Success(r.Id);
    }

    // ===================================================================== Reading

    private async Task<IReadOnlyList<LeaveListItemDto>> RowsAsync(IEnumerable<LeaveRequest> list, HashSet<int> waiting, CancellationToken ct)
    {
        var rows = list.ToList();
        if (rows.Count == 0) return [];
        var typeNames = (await types.ListAsync(ct: ct)).ToDictionary(t => t.Id, t => t.Name);
        var deptNames = (await departments.ListAsync(ct: ct)).ToDictionary(d => d.Id, d => d.Name);
        return rows.Select(r => new LeaveListItemDto(r.Id, r.Number, r.EmployeeName, r.EmployeeNumber, deptNames.GetValueOrDefault(r.DepartmentId, ""),
            typeNames.GetValueOrDefault(r.LeaveTypeId, "?"), r.StartDate, r.EndDate, r.Days, r.Status, waiting.Contains(r.Id))).ToList();
    }

    public async Task<IReadOnlyList<LeaveListItemDto>> SearchAsync(LeaveFilter filter, CancellationToken ct = default)
    {
        var visible = await VisibleAsync(ct);
        // The year narrows only "All": what waits, is pending or is coming up is shown whatever its year (e.g. January leave
        // applied for in December).
        var year = filter.Year ?? Today.Year;
        IEnumerable<LeaveRequest> q = filter.Tab == "all"
            ? (await requests.ListAsync(r => r.StartDate.Year == year || r.EndDate.Year == year, ct)).Where(visible)
            : (await requests.ListAsync(r => r.Status == LeaveStatus.ManagerApproval || r.Status == LeaveStatus.HrApproval ||
                                             (r.Status == LeaveStatus.Approved && r.EndDate >= Today), ct)).Where(visible);
        if (filter.DepartmentId is { } dep) q = q.Where(r => r.DepartmentId == dep);
        if (filter.LeaveTypeId is { } type) q = q.Where(r => r.LeaveTypeId == type);
        var list = q.ToList();
        var waiting = new HashSet<int>();
        foreach (var r in list.Where(r => LeaveWorkflow.IsPending(r.Status)))
            if (await DecideProblemAsync(r, ct) is null) waiting.Add(r.Id);
        list = filter.Tab switch
        {
            "waiting" => list.Where(r => waiting.Contains(r.Id)).ToList(),
            "pending" => list.Where(r => LeaveWorkflow.IsPending(r.Status)).ToList(),
            "upcoming" => list.Where(r => r.Status == LeaveStatus.Approved && r.EndDate >= Today).ToList(),
            _ => list
        };
        return await RowsAsync(list.OrderBy(r => waiting.Contains(r.Id) ? 0 : 1).ThenByDescending(r => r.StartDate), waiting, ct);
    }

    /// <summary>The requests waiting for me (My tasks), oldest first.</summary>
    public async Task<IReadOnlyList<LeaveWorkItemDto>> MyWorkAsync(CancellationToken ct = default)
    {
        if (me.UserId is not { } uid || !IsOn) return [];
        var manage = MayManage;
        var open = await requests.ListAsync(r => (r.Status == LeaveStatus.ManagerApproval && r.ManagerUserId == uid) || (r.Status == LeaveStatus.HrApproval && manage), ct);
        var typeNames = (await types.ListAsync(ct: ct)).ToDictionary(t => t.Id, t => t.Name);
        var work = new List<LeaveWorkItemDto>();
        foreach (var r in open)
            if (await DecideProblemAsync(r, ct) is null)
                work.Add(new(r.Id, r.Number, r.EmployeeName, typeNames.GetValueOrDefault(r.LeaveTypeId, "?"), r.StartDate, r.Days, r.Status, r.StatusChangedAt));
        return work.OrderBy(w => w.Since).ToList();
    }

    public async Task<LeaveDetailsDto?> GetAsync(int id, CancellationToken ct = default)
    {
        if (await requests.GetByIdAsync(id, ct) is not { } r || !(await VisibleAsync(ct))(r)) return null;
        var t = (await types.GetByIdAsync(r.LeaveTypeId, ct))!;
        var own = r.EmployeeUserId == me.UserId;
        var history = (await steps.ListAsync(x => x.LeaveRequestId == r.Id, ct)).OrderBy(x => x.ActionAt).ThenBy(x => x.Id).ToList();
        var names = await users.GetDisplayNamesAsync(new[] { r.ManagerUserId, r.ReliefUserId }.OfType<string>(), ct);
        var hol = await HolidaysAsync(r.EndDate.Year, r.EndDate.Year + 1, ct);
        var decideProblem = LeaveWorkflow.IsPending(r.Status) ? await DecideProblemAsync(r, ct) : "";
        var wouldDecide = LeaveWorkflow.IsPending(r.Status) && IsStageApprover(r);
        var employee = await employees.GetByIdAsync(r.EmployeeId, ct);
        decimal? after = null;
        if (t.HasBalance && employee is not null && (LeaveWorkflow.IsPending(r.Status) || !own))
            after = (await BalanceAsync(employee, t, r.StartDate.Year, null, ct)).Available;

        return new LeaveDetailsDto
        {
            Id = r.Id, Number = r.Number, EmployeeId = r.EmployeeId, EmployeeName = r.EmployeeName, EmployeeNumber = r.EmployeeNumber,
            DepartmentName = (await departments.GetByIdAsync(r.DepartmentId, ct))?.Name ?? "", TypeName = t.Name, Paid = t.Paid,
            StartDate = r.StartDate, EndDate = r.EndDate, BackOn = LeaveWorkflow.BackOn(r.EndDate, hol), Days = r.Days, DaysBeforeRecall = r.DaysBeforeRecall,
            Reason = r.Reason, ReliefName = r.ReliefUserId is { } rel ? names.GetValueOrDefault(rel) : null, HasDocument = r.AttachmentId is not null,
            Status = r.Status, ManagerName = r.ManagerUserId is { } m ? names.GetValueOrDefault(m) : null,
            StartedWithHr = history.FirstOrDefault()?.ToStatus is LeaveStatus.HrApproval or LeaveStatus.Approved, AvailableAfter = after,
            History = history.Select(x => new LeaveHistoryDto(x.Action, x.FromStatus, x.ToStatus, x.ActorName, x.Comments, x.ActionAt)).ToList(),
            Clashes = own ? [] : await ClashesAsync(r, ct),
            IsOwn = own, CanDecide = decideProblem is null, DecideBlockedReason = wouldDecide ? decideProblem : null,
            CanCancel = r.StartDate > Today && (LeaveWorkflow.IsPending(r.Status) || r.Status == LeaveStatus.Approved) && (own || MayManage),
            CanRecall = MayManage && !own && r.Status == LeaveStatus.Approved && r.StartDate <= Today && r.EndDate >= Today
        };
    }

    /// <summary>Colleagues in the same department (and the relief officer) away at the same time, for the approvers.</summary>
    private async Task<IReadOnlyList<LeaveClashDto>> ClashesAsync(LeaveRequest r, CancellationToken ct)
    {
        var others = (await requests.ListAsync(x => x.Id != r.Id && x.StartDate <= r.EndDate && x.EndDate >= r.StartDate &&
                                                    (x.DepartmentId == r.DepartmentId || x.EmployeeUserId == r.ReliefUserId), ct))
            .Where(x => x.Status is LeaveStatus.Approved || LeaveWorkflow.IsPending(x.Status)).ToList();
        return others.Select(x => new LeaveClashDto(x.EmployeeName, x.StartDate, x.EndDate, x.Status, x.EmployeeUserId == r.ReliefUserId))
            .OrderByDescending(x => x.IsRelief).ThenBy(x => x.StartDate).ToList();
    }

    public async Task<FileDownload?> OpenDocumentAsync(int id, CancellationToken ct = default)
    {
        if (await requests.GetByIdAsync(id, ct) is not { AttachmentId: { } a } r || !(await VisibleAsync(ct))(r)) return null;
        return await files.OpenAsync(AttachmentOwners.LeaveRequest, r.Id, a, ct);
    }

    /// <summary>"Who's away" for a month: approved and pending leave of the people I may see.</summary>
    public async Task<LeaveCalendarDto> CalendarAsync(int year, int month, int? departmentId, CancellationToken ct = default)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var visible = await VisibleAsync(ct);
        var list = (await requests.ListAsync(r => r.StartDate <= last && r.EndDate >= first && (departmentId == null || r.DepartmentId == departmentId), ct))
            .Where(r => r.Status is LeaveStatus.Approved or LeaveStatus.Recalled || LeaveWorkflow.IsPending(r.Status)).Where(visible).ToList();
        var typeNames = (await types.ListAsync(ct: ct)).ToDictionary(t => t.Id, t => t.Name);
        var deptNames = (await departments.ListAsync(ct: ct)).ToDictionary(d => d.Id, d => d.Name);
        var rows = list.GroupBy(r => r.EmployeeId).Select(g => new LeaveCalendarRow(g.First().EmployeeName, deptNames.GetValueOrDefault(g.First().DepartmentId, ""),
                g.Select(r => new LeaveCalendarSpan(r.Id, typeNames.GetValueOrDefault(r.LeaveTypeId, "?"), r.StartDate, r.EndDate, // (a recall shortens EndDate)
                    LeaveWorkflow.IsPending(r.Status))).ToList()))
            .OrderBy(r => r.DepartmentName).ThenBy(r => r.Name).ToList();
        var days = Enumerable.Range(0, last.Day).Select(i => first.AddDays(i)).ToList();
        return new LeaveCalendarDto(year, month, days, await HolidaysAsync(year, year, ct), rows);
    }

    // ===================================================================== Deciding

    private bool IsStageApprover(LeaveRequest r) => r.Status switch
    {
        LeaveStatus.ManagerApproval => r.ManagerUserId is not null && r.ManagerUserId == me.UserId,
        LeaveStatus.HrApproval => MayManage,
        _ => false
    };

    private async Task<string?> DecideProblemAsync(LeaveRequest r, CancellationToken ct)
    {
        if (!LeaveWorkflow.IsPending(r.Status)) return "The request is not waiting for a decision.";
        if (!IsStageApprover(r)) return r.Status == LeaveStatus.ManagerApproval ? "Only the employee's line manager decides this stage." : "Only HR decides this stage.";
        if (r.EmployeeUserId == me.UserId) return "You cannot approve your own leave.";
        if (await steps.AnyAsync(x => x.LeaveRequestId == r.Id && x.Action == LeaveAction.Approved && x.ActorUserId == me.UserId, ct))
            return "You approved the first stage, so someone else in HR must decide this one.";
        return null;
    }

    public async Task<Result> ApproveAsync(int id, string? comments, CancellationToken ct = default)
    {
        if (await requests.GetByIdAsync(id, ct) is not { } r || !(await VisibleAsync(ct))(r)) return Result.Failure("Leave request not found.");
        if (await DecideProblemAsync(r, ct) is { } problem) return Result.Failure(problem);
        var t = (await types.GetByIdAsync(r.LeaveTypeId, ct))!;
        var next = r.Status == LeaveStatus.ManagerApproval ? LeaveStatus.HrApproval : LeaveStatus.Approved;
        r.RecordStep(LeaveAction.Approved, next, me.UserId, scope.UserName, Clean(comments), DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return saved;
        if (next == LeaveStatus.Approved) await AfterApprovalAsync(r, t, ct);
        else await TellApproverAsync(r, t, ct);
        return saved;
    }

    public async Task<Result> RejectAsync(int id, string? reason, CancellationToken ct = default)
    {
        if (await requests.GetByIdAsync(id, ct) is not { } r || !(await VisibleAsync(ct))(r)) return Result.Failure("Leave request not found.");
        if (await DecideProblemAsync(r, ct) is { } problem) return Result.Failure(problem);
        reason = Clean(reason);
        if (reason is null || reason.Length < 5) return Result.Failure("Say why the leave is not approved.");
        r.RecordStep(LeaveAction.Rejected, LeaveStatus.Rejected, me.UserId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded)
            await mailer.ToUserAsync(r.EmployeeUserId, $"Leave {r.Number} not approved",
                $"Your leave from {D(r.StartDate)} to {D(r.EndDate)} was not approved by {E(scope.UserName)}: {E(reason)}",
                links.Leave(r.Id), "Open the request", ct);
        return saved;
    }

    /// <summary>Cancel before the leave starts: the employee, or HR. The days go back to the balance.</summary>
    public async Task<Result> CancelAsync(int id, string? reason, CancellationToken ct = default)
    {
        if (await requests.GetByIdAsync(id, ct) is not { } r || !(await VisibleAsync(ct))(r)) return Result.Failure("Leave request not found.");
        var own = r.EmployeeUserId == me.UserId;
        if (!own && !MayManage) return Result.Failure("Only the employee or HR can cancel leave.");
        if (r.StartDate <= Today) return Result.Failure("The leave has started: ask HR to recall you instead.");
        if (!(LeaveWorkflow.IsPending(r.Status) || r.Status == LeaveStatus.Approved)) return Result.Failure("This request can no longer be cancelled.");
        reason = Clean(reason);
        var wasApproved = r.Status == LeaveStatus.Approved;
        var waitingFor = r.Status == LeaveStatus.ManagerApproval ? r.ManagerUserId : null;
        r.RecordStep(LeaveAction.Cancelled, LeaveStatus.Cancelled, me.UserId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return saved;
        var html = $"{E(scope.UserName)} cancelled the leave of <b>{E(r.EmployeeName)}</b> from {D(r.StartDate)} to {D(r.EndDate)} ({E(r.Number)})." +
                   (reason is null ? "" : $" {E(reason)}");
        if (!own) await mailer.ToUserAsync(r.EmployeeUserId, $"Leave {r.Number} cancelled", html, links.Leave(r.Id), "Open the request", ct);
        foreach (var uid in new[] { waitingFor, wasApproved ? r.ManagerUserId : null, wasApproved ? r.ReliefUserId : null }.OfType<string>().Distinct())
            await mailer.ToUserAsync(uid, $"Leave {r.Number} cancelled", html, links.Leave(r.Id), "Open the request", ct);
        return saved;
    }

    /// <summary>HR calls the employee back: they are back at work on <paramref name="backOn"/>; the days not taken return to the balance.</summary>
    public async Task<Result> RecallAsync(int id, DateOnly? backOn, string? reason, CancellationToken ct = default)
    {
        if (!MayManage) return Result.Failure("Only HR recalls staff from leave.");
        if (await requests.GetByIdAsync(id, ct) is not { } r) return Result.Failure("Leave request not found.");
        if (r.EmployeeUserId == me.UserId) return Result.Failure("You cannot recall yourself.");
        if (r.Status != LeaveStatus.Approved || r.StartDate > Today || r.EndDate < Today) return Result.Failure("Only leave that is running can be recalled.");
        reason = Clean(reason);
        if (reason is null || reason.Length < 5) return Result.Failure("Say why the employee is recalled.");
        if (backOn is not { } back || back <= r.StartDate || back > r.EndDate) return Result.Failure("Enter the day the employee is back at work (after the first day, up to the last).");
        var taken = LeaveWorkflow.WorkingDays(r.StartDate, back.AddDays(-1), await HolidaysAsync(r.StartDate.Year, r.StartDate.Year, ct));
        (r.DaysBeforeRecall, r.Days, r.EndDate) = (r.Days, taken, back.AddDays(-1));
        r.RecordStep(LeaveAction.Recalled, LeaveStatus.Recalled, me.UserId, scope.UserName, $"Back at work on {D(back)}: {reason}", DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded)
            foreach (var uid in new[] { r.EmployeeUserId, r.ManagerUserId }.OfType<string>().Distinct())
                await mailer.ToUserAsync(uid, $"Recalled from leave ({r.Number})",
                    $"<b>{E(r.EmployeeName)}</b> is recalled from leave and back at work on <b>{D(back)}</b>: {E(reason)}. " +
                    $"{r.DaysBeforeRecall - r.Days:0.#} day(s) go back to the balance.", links.Leave(r.Id), "Open the request", ct);
        return saved;
    }

    // ===================================================================== Messages and the daily job

    private async Task TellApproverAsync(LeaveRequest r, LeaveType t, CancellationToken ct)
    {
        var subject = $"Leave to approve: {r.EmployeeName}";
        var html = $"<b>{E(r.EmployeeName)}</b> applied for {E(t.Name.ToLowerInvariant())}: {D(r.StartDate)} to {D(r.EndDate)} ({r.Days:0.#} working day(s))." +
                   (r.Reason is null ? "" : $" {E(r.Reason)}");
        if (r.Status == LeaveStatus.ManagerApproval)
            await mailer.ToUserAsync(r.ManagerUserId, subject, html, links.Leave(r.Id), "Open the request", ct);
        else
            foreach (var role in new[] { Roles.HrAdministrator, Roles.HrManager })
                await mailer.ToRoleAsync(role, [r.EmployeeUserId], subject, html, links.Leave(r.Id), "Open the request", ct);
    }

    private async Task AfterApprovalAsync(LeaveRequest r, LeaveType t, CancellationToken ct)
    {
        var back = LeaveWorkflow.BackOn(r.EndDate, await HolidaysAsync(r.EndDate.Year, r.EndDate.Year + 1, ct));
        await mailer.ToUserAsync(r.EmployeeUserId, $"Leave approved: {D(r.StartDate)} to {D(r.EndDate)}",
            $"Your {E(t.Name.ToLowerInvariant())} ({E(r.Number)}) is approved: {D(r.StartDate)} to {D(r.EndDate)}, {r.Days:0.#} working day(s). " +
            $"You are expected back on <b>{back.ToString("dddd d MMMM yyyy", Gb)}</b>.", links.Leave(r.Id), "Open the request", ct);
        if (r.ReliefUserId is { } relief)
            await mailer.ToUserAsync(relief, $"You cover for {r.EmployeeName}",
                $"<b>{E(r.EmployeeName)}</b> is on leave from {D(r.StartDate)} to {D(r.EndDate)} and named you to cover their work.",
                links.Home(), "Open GRSMS", ct);
        if (r.Status == LeaveStatus.Approved && r.ManagerUserId is null && await employees.GetByIdAsync(r.EmployeeId, ct) is { } e &&
            await ManagerOfAsync(e, ct) is { } manager && manager != me.UserId) // recorded by HR: the line manager is told
            await mailer.ToUserAsync(manager, $"{r.EmployeeName} is on leave",
                $"HR recorded {E(t.Name.ToLowerInvariant())} for <b>{E(r.EmployeeName)}</b>: {D(r.StartDate)} to {D(r.EndDate)}.", links.Leave(r.Id), "Open the request", ct);
    }

    /// <summary>
    /// The daily job: reminds the employee and their line manager the day before leave starts, and chases requests waiting
    /// <see cref="NudgeAfterDays"/> days or more with their approver (once per stage). Reminders only when <paramref name="remind"/>
    /// (the worker passes false before the morning hour, so nobody is messaged at night).
    /// Trust pass (1 Dec 2026, docs/46): every run, requests waiting for a line manager follow the employee's current approver
    /// (<see cref="RefreshManagersAsync"/>), so nothing waits for someone who has left or no longer manages them.
    /// </summary>
    public async Task<LeaveRunResult> RunDailyAsync(DateOnly today, CancellationToken ct = default, bool remind = true)
    {
        if (!IsOn) return new(0, 0);
        await RefreshManagersAsync(ct);
        if (!remind) return new(0, 0);
        int reminded = 0, nudged = 0;
        var tomorrow = today.AddDays(1);
        foreach (var r in await requests.ListAsync(r => r.Status == LeaveStatus.Approved && r.StartDate == tomorrow, ct))
        {
            if (!await notifications.ClaimReminderAsync($"leave-start:{r.Id}", ct)) continue;
            foreach (var uid in new[] { r.EmployeeUserId, r.ManagerUserId }.OfType<string>().Distinct())
                await mailer.ToUserAsync(uid, $"Leave starts tomorrow: {r.EmployeeName}",
                    $"The leave of <b>{E(r.EmployeeName)}</b> starts tomorrow, {D(r.StartDate)}, until {D(r.EndDate)} ({E(r.Number)}).",
                    links.Leave(r.Id), "Open the request", ct);
            reminded++;
        }
        var limit = DateTime.UtcNow.AddDays(-NudgeAfterDays);
        foreach (var r in await requests.ListAsync(r => (r.Status == LeaveStatus.ManagerApproval || r.Status == LeaveStatus.HrApproval) && r.StatusChangedAt <= limit, ct))
        {
            if (!await notifications.ClaimReminderAsync($"leave-nudge:{r.Id}:{r.Status}:{r.ManagerUserId}", ct)) continue;
            if (await types.GetByIdAsync(r.LeaveTypeId, ct) is { } t) await TellApproverAsync(r, t, ct);
            nudged++;
        }
        if (reminded + nudged > 0) logger.LogInformation("Leave: {Reminded} start reminders, {Nudged} approvers chased", reminded, nudged);
        return new(reminded, nudged);
    }

    /// <summary>
    /// Requests waiting for a line manager follow the employee's CURRENT approver (each saved on its own). Returns how many moved.
    /// Trust pass (1 Dec 2026, docs/46 T1 and §3.2, GREL's decision): when the employee now reports to someone else (new line
    /// manager, transfer, new Head of Department) the request goes to that person; when the approver's account is switched off
    /// it goes to the Head of Department, as a new request would; when there is nobody, it moves on to HR.
    /// </summary>
    public async Task<int> RefreshManagersAsync(CancellationToken ct = default)
    {
        var moved = 0;
        foreach (var id in (await requests.ListAsync(r => r.Status == LeaveStatus.ManagerApproval, ct)).Select(r => r.Id).ToList())
        {
            if (await requests.GetByIdAsync(id, ct) is not { Status: LeaveStatus.ManagerApproval } r) continue;
            if (await employees.GetByIdAsync(r.EmployeeId, ct) is not { } e) continue;
            var now = DateTime.UtcNow;
            var current = await ManagerOfAsync(e, ct);
            if (current == r.ManagerUserId) continue;
            if (current is null)
                r.RecordStep(LeaveAction.Reassigned, LeaveStatus.HrApproval, null, "GRSMS",
                    "There is no active line manager or Head of Department to decide, so the request moved on to HR.", now);
            else
            {
                var name = (await users.GetDisplayNamesAsync([current], ct)).GetValueOrDefault(current, "the new line manager");
                r.ManagerUserId = current;
                r.StatusChangedAt = now; // the chaser counts from now, for the new approver
                r.RecordStep(LeaveAction.Reassigned, LeaveStatus.ManagerApproval, null, "GRSMS",
                    $"The employee's line manager changed, so the request now waits for {name}.", now);
            }
            if (!(await SaveAsync(ct)).Succeeded) continue;
            if (await types.GetByIdAsync(r.LeaveTypeId, ct) is { } t) await TellApproverAsync(r, t, ct);
            moved++;
        }
        if (moved > 0) logger.LogInformation("Leave: {Moved} waiting requests moved to the employee's current approver", moved);
        return moved;
    }

    /// <summary>For payroll: the working days of unpaid leave an employee took in a month.</summary>
    public async Task<int> UnpaidDaysAsync(int employeeId, int year, int month, CancellationToken ct = default)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var unpaid = (await types.ListAsync(t => !t.Paid, ct)).Select(t => t.Id).ToList();
        var list = (await requests.ListAsync(r => r.EmployeeId == employeeId && unpaid.Contains(r.LeaveTypeId) && r.StartDate <= last && r.EndDate >= first, ct))
            .Where(r => r.Status is LeaveStatus.Approved or LeaveStatus.Recalled).ToList();
        var hol = await HolidaysAsync(year, year, ct);
        return list.Sum(r => LeaveWorkflow.WorkingDays(r.StartDate < first ? first : r.StartDate, r.EndDate > last ? last : r.EndDate, hol));
    }

    private Task<Result> SaveAsync(CancellationToken ct) => unitOfWork.TrySaveAsync(ConflictMessage, ct);
}
