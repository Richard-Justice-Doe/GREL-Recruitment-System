using System.ComponentModel.DataAnnotations;
using Grsms.Domain.Common;

namespace Grsms.Domain.Leave;

// Phase 30 (1 December 2026, docs/45): leave management. Employees apply, the line manager (or the Head of Department when
// there is none) approves, then HR. Working days are Monday to Friday, minus GREL's public holidays. Annual leave days come
// from the employee's grade. Switched on by the Super Admin (Modules in use).

/// <summary>A kind of leave (annual, casual, sick, ...), kept by the HR Manager on the Leave setup page.</summary>
public class LeaveType : BaseEntity
{
    /// <summary>Short code, e.g. "ANNUAL". Unique.</summary>
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Working days per leave year when <see cref="HasBalance"/> (and no grade entitlement applies).</summary>
    public decimal DaysPerYear { get; set; }

    /// <summary>True: limited by a yearly balance. False: no limit, each request is judged by the approvers (sick, study, unpaid).</summary>
    public bool HasBalance { get; set; }

    /// <summary>True for annual leave: the days come from the employee's grade (Leave setup), else <see cref="DaysPerYear"/>.</summary>
    public bool DaysByGrade { get; set; }

    /// <summary>False = unpaid leave (payroll deducts these days).</summary>
    public bool Paid { get; set; } = true;

    /// <summary>Unused days that move to the next year, at most.</summary>
    public decimal MaxCarryForwardDays { get; set; }

    /// <summary>A supporting document (e.g. a medical certificate) is required for requests longer than this many days; null = never.</summary>
    public int? DocumentAfterDays { get; set; }

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid Version { get; set; } = Guid.NewGuid();
}

/// <summary>Days per year of a leave type for one grade (annual leave by grade).</summary>
public class LeaveGradeEntitlement : BaseEntity
{
    public int LeaveTypeId { get; set; }
    public int GradeId { get; set; }
    public decimal Days { get; set; }
}

/// <summary>A public holiday: never counted as a leave day.</summary>
public class PublicHoliday : BaseEntity
{
    public DateOnly Date { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// One employee's balance of one leave type for one year. Created when first needed: the entitlement (grade or type), plus the
/// unused days carried from the year before (up to the type's limit). Taken and booked days are counted from the requests.
/// </summary>
public class LeaveBalance : BaseEntity
{
    public int EmployeeId { get; set; }
    public int LeaveTypeId { get; set; }
    public int Year { get; set; }
    public decimal Entitled { get; set; }
    public decimal CarriedForward { get; set; }

    /// <summary>HR's adjustments (+ or -), e.g. opening balances of staff hired before GRSMS.</summary>
    public decimal Adjusted { get; set; }
    public string? AdjustmentNote { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public enum LeaveStatus
{
    [Display(Name = "Line manager approval")] ManagerApproval,
    [Display(Name = "HR approval")] HrApproval,
    [Display(Name = "Approved")] Approved,
    [Display(Name = "Rejected")] Rejected,
    [Display(Name = "Cancelled")] Cancelled,

    /// <summary>Approved, then HR called the employee back before the end: <see cref="LeaveRequest.Days"/> is what was taken.</summary>
    [Display(Name = "Recalled")] Recalled
}

public enum LeaveAction
{
    [Display(Name = "Applied")] Applied,
    [Display(Name = "Recorded by HR")] Recorded,
    [Display(Name = "Approved")] Approved,
    [Display(Name = "Rejected")] Rejected,
    [Display(Name = "Cancelled")] Cancelled,
    [Display(Name = "Recalled")] Recalled,

    /// <summary>The approver left GREL: the request moved on to HR (or was cancelled because the employee left).</summary>
    [Display(Name = "Moved on: someone left GREL")] Reassigned
}

/// <summary>
/// The rules of a leave request, in one place:
///
///   Applied ─► 1. Line manager (the Head of Department when none) ─► 2. HR ─► Approved ─(HR recalls)─► Recalled
///                  └──────────────── reject (with a reason) ─► Rejected
///   Cancel: the employee, until the leave starts. HR can record leave for an employee (e.g. sick leave): approved at once.
///
///   * Days = working days (Monday to Friday) minus public holidays. A request stays within one leave year.
///   * Types with a balance: the request may not exceed what is left (approved and pending requests both count).
///   * Nobody approves their own leave; stage 1 is skipped when the employee has no line manager and no Head (or is the Head).
/// </summary>
public static class LeaveWorkflow
{
    public static bool IsPending(LeaveStatus s) => s is LeaveStatus.ManagerApproval or LeaveStatus.HrApproval;

    /// <summary>Counts against the balance: approved, recalled (the part taken) and pending (booked).</summary>
    public static bool Counts(LeaveStatus s) => s is LeaveStatus.Approved or LeaveStatus.Recalled || IsPending(s);

    public static bool IsWorkingDay(DateOnly d, IReadOnlySet<DateOnly> holidays) =>
        d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !holidays.Contains(d);

    /// <summary>Working days from <paramref name="start"/> to <paramref name="end"/> (both included).</summary>
    public static int WorkingDays(DateOnly start, DateOnly end, IReadOnlySet<DateOnly> holidays)
    {
        var n = 0;
        for (var d = start; d <= end; d = d.AddDays(1))
            if (IsWorkingDay(d, holidays)) n++;
        return n;
    }

    /// <summary>The first working day after <paramref name="end"/> (when the employee is back).</summary>
    public static DateOnly BackOn(DateOnly end, IReadOnlySet<DateOnly> holidays)
    {
        var d = end.AddDays(1);
        while (!IsWorkingDay(d, holidays)) d = d.AddDays(1);
        return d;
    }

    /// <summary>To the nearest half day.</summary>
    public static decimal HalfDays(decimal days) => Math.Round(days * 2, MidpointRounding.AwayFromZero) / 2;

    /// <summary>The part of <paramref name="year"/> from <paramref name="from"/> to 31 December (0 to 1, by calendar days).</summary>
    public static decimal ShareFrom(int year, DateOnly from)
    {
        var first = new DateOnly(year, 1, 1);
        var last = new DateOnly(year, 12, 31);
        if (from <= first) return 1;
        if (from > last) return 0;
        return (decimal)(last.DayNumber - from.DayNumber + 1) / (last.DayNumber - first.DayNumber + 1);
    }

    /// <summary>
    /// Trust pass (1 Dec 2026, docs/46 §3.3, GREL's decision): a year's days by grade, PRO RATA when the grade changed during the
    /// year. <paramref name="lines"/> = (date the grade took effect, that grade's days per year), from the job history. The grade in
    /// force on 1 January (or, for someone who joined during the year, their first grade) counts from 1 January, so joining
    /// mid-year still gives the full year's days, as before. Rounded to the nearest half day.
    /// </summary>
    public static decimal ProRata(int year, IEnumerable<(DateOnly From, decimal Days)> lines)
    {
        var first = new DateOnly(year, 1, 1);
        var ordered = lines.Where(l => l.From.Year <= year).OrderBy(l => l.From).ToList();
        if (ordered.Count == 0) return 0;
        var atStart = ordered.FindLastIndex(l => l.From <= first);
        var segments = new List<(DateOnly From, decimal Days)> { (first, ordered[Math.Max(atStart, 0)].Days) };
        segments.AddRange(ordered.Where(l => l.From > first));
        decimal total = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var share = ShareFrom(year, segments[i].From) - (i + 1 < segments.Count ? ShareFrom(year, segments[i + 1].From) : 0);
            total += segments[i].Days * share;
        }
        return HalfDays(total);
    }

    /// <summary>The eight types created with the module (HR adjusts the days on Leave setup before use).</summary>
    public static readonly IReadOnlyList<(int Id, string Code, string Name, decimal Days, bool HasBalance, bool ByGrade, bool Paid, decimal Carry, int? DocAfter)> DefaultTypes =
    [
        (1, "ANNUAL", "Annual leave", 15, true, true, true, 5, null),
        (2, "CASUAL", "Casual leave", 5, true, false, true, 0, null),
        (3, "SICK", "Sick leave", 0, false, false, true, 0, 2),
        (4, "MATERNITY", "Maternity leave", 60, true, false, true, 0, 0),
        (5, "PATERNITY", "Paternity leave", 5, true, false, true, 0, null),
        (6, "COMPASSIONATE", "Compassionate leave", 5, true, false, true, 0, null),
        (7, "STUDY", "Study leave", 0, false, false, true, 0, 0),
        (8, "UNPAID", "Unpaid leave", 0, false, false, false, 0, null)
    ];
}

/// <summary>One leave request (e.g. LV-2026-0004).</summary>
public class LeaveRequest : BaseEntity
{
    public string Number { get; set; } = string.Empty;
    public int EmployeeId { get; set; }
    public string EmployeeUserId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string EmployeeNumber { get; set; } = string.Empty;

    /// <summary>The employee's department when applied: who sees it.</summary>
    public int DepartmentId { get; set; }

    public int LeaveTypeId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }

    /// <summary>Working days. After a recall: the days actually taken.</summary>
    public decimal Days { get; set; }

    /// <summary>The days first approved, before a recall (null otherwise).</summary>
    public decimal? DaysBeforeRecall { get; set; }

    public string? Reason { get; set; }

    /// <summary>Who covers the work (optional); told when the leave is approved.</summary>
    public string? ReliefUserId { get; set; }

    /// <summary>The supporting document (Attachment of owner "LeaveRequest"), when one was uploaded.</summary>
    public int? AttachmentId { get; set; }

    public LeaveStatus Status { get; set; }
    public DateTime StatusChangedAt { get; set; }
    public string RaisedByUserId { get; set; } = string.Empty;

    /// <summary>The approver of stage 1 (line manager or Head of Department); null when it started with HR.</summary>
    public string? ManagerUserId { get; set; }

    public Guid Version { get; set; } = Guid.NewGuid();
    public ICollection<LeaveRequestAction> Actions { get; set; } = new List<LeaveRequestAction>();

    public void RecordStep(LeaveAction action, LeaveStatus newStatus, string? actorUserId, string actorName, string? comments, DateTime now)
    {
        Actions.Add(new LeaveRequestAction
        {
            Action = action, FromStatus = Status, ToStatus = newStatus, ActorUserId = actorUserId, ActorName = actorName, Comments = comments, ActionAt = now
        });
        if (newStatus != Status) StatusChangedAt = now;
        Status = newStatus;
        Version = Guid.NewGuid();
    }
}

/// <summary>One line of a leave request's history. Never edited.</summary>
public class LeaveRequestAction : BaseEntity
{
    public int LeaveRequestId { get; set; }
    public LeaveAction Action { get; set; }
    public LeaveStatus FromStatus { get; set; }
    public LeaveStatus ToStatus { get; set; }
    public string? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string? Comments { get; set; }
    public DateTime ActionAt { get; set; }
}
