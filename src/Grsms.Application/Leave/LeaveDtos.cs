using System.ComponentModel.DataAnnotations;
using Grsms.Domain.Leave;

namespace Grsms.Application.Leave;

// Phase 30 (1 December 2026, docs/45): leave management. The rules are in LeaveWorkflow (Domain) and LeaveService.

/// <summary>Apply for leave (or, for HR, record leave for an employee).</summary>
public class LeaveForm
{
    /// <summary>HR recording leave for someone; empty when applying for oneself.</summary>
    public int? EmployeeId { get; set; }

    [Display(Name = "Type of leave")]
    public int? LeaveTypeId { get; set; }

    [Display(Name = "First day")]
    public DateOnly? StartDate { get; set; }

    [Display(Name = "Last day")]
    public DateOnly? EndDate { get; set; }

    [Display(Name = "Reason / note"), StringLength(1000)]
    public string? Reason { get; set; }

    [Display(Name = "Who covers your work")]
    public string? ReliefUserId { get; set; }
}

public record LeaveTypeOption(int Id, string Name, bool HasBalance, decimal? Available, int? DocumentAfterDays, bool Paid);

/// <summary>One line of an employee's balances for a year.</summary>
public record LeaveBalanceDto(int LeaveTypeId, string TypeName, bool HasBalance, bool Paid, decimal Entitled, decimal CarriedForward, decimal Adjusted,
    string? AdjustmentNote, decimal Taken, decimal Booked, decimal Available);

public record LeaveListItemDto(int Id, string Number, string EmployeeName, string EmployeeNumber, string DepartmentName, string TypeName,
    DateOnly StartDate, DateOnly EndDate, decimal Days, LeaveStatus Status, bool WaitingForMe);

public record LeaveHistoryDto(LeaveAction Action, LeaveStatus FromStatus, LeaveStatus ToStatus, string ActorName, string? Comments, DateTime At);

/// <summary>Someone else from the team (or the relief officer) away at the same time.</summary>
public record LeaveClashDto(string Name, DateOnly StartDate, DateOnly EndDate, LeaveStatus Status, bool IsRelief);

public class LeaveDetailsDto
{
    public int Id { get; init; }
    public string Number { get; init; } = "";
    public int EmployeeId { get; init; }
    public string EmployeeName { get; init; } = "";
    public string EmployeeNumber { get; init; } = "";
    public string DepartmentName { get; init; } = "";
    public string TypeName { get; init; } = "";
    public bool Paid { get; init; }
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    public DateOnly BackOn { get; init; }
    public decimal Days { get; init; }
    public decimal? DaysBeforeRecall { get; init; }
    public string? Reason { get; init; }
    public string? ReliefName { get; init; }
    public bool HasDocument { get; init; }
    public LeaveStatus Status { get; init; }
    public string? ManagerName { get; init; }
    public bool StartedWithHr { get; init; }
    public decimal? AvailableAfter { get; init; }
    public IReadOnlyList<LeaveHistoryDto> History { get; init; } = [];
    public IReadOnlyList<LeaveClashDto> Clashes { get; init; } = [];
    public bool IsOwn { get; init; }
    public bool CanDecide { get; init; }
    public string? DecideBlockedReason { get; init; }
    public bool CanCancel { get; init; }
    public bool CanRecall { get; init; }
}

public record LeaveWorkItemDto(int Id, string Number, string EmployeeName, string TypeName, DateOnly StartDate, decimal Days, LeaveStatus Status, DateTime Since);

/// <param name="Tab">"waiting" (for me), "upcoming" (approved, not finished), "pending", "all".</param>
public class LeaveFilter
{
    public string Tab { get; set; } = "waiting";
    public int? DepartmentId { get; set; }
    public int? LeaveTypeId { get; set; }
    public int? Year { get; set; }
}

/// <summary>"Who's away": one row per person with leave in the month, one cell per day.</summary>
public record LeaveCalendarDto(int Year, int Month, IReadOnlyList<DateOnly> Days, IReadOnlySet<DateOnly> Holidays, IReadOnlyList<LeaveCalendarRow> Rows);

public record LeaveCalendarRow(string Name, string DepartmentName, IReadOnlyList<LeaveCalendarSpan> Spans);

public record LeaveCalendarSpan(int RequestId, string TypeName, DateOnly StartDate, DateOnly EndDate, bool Pending);

/// <summary>My leave page.</summary>
public record MyLeaveDto(int EmployeeId, int Year, IReadOnlyList<LeaveBalanceDto> Balances, IReadOnlyList<LeaveListItemDto> Requests);

/// <summary>HR's balances page: everyone's balances of one type for a year.</summary>
public record LeaveBalanceRowDto(int EmployeeId, string EmployeeName, string EmployeeNumber, string DepartmentName, string? GradeName, LeaveBalanceDto Balance);

/// <summary>What the daily job did.</summary>
public record LeaveRunResult(int StartReminders, int Nudges);

// ---------------------------------------------------------------- Leave setup

public class LeaveTypeForm
{
    public int? Id { get; set; }

    [Display(Name = "Code"), StringLength(20)]
    public string? Code { get; set; }

    [Display(Name = "Name"), StringLength(100)]
    public string? Name { get; set; }

    [Display(Name = "Days per year")]
    public decimal DaysPerYear { get; set; }

    [Display(Name = "Limited by a yearly balance")]
    public bool HasBalance { get; set; }

    [Display(Name = "Days by grade")]
    public bool DaysByGrade { get; set; }

    [Display(Name = "Paid")]
    public bool Paid { get; set; } = true;

    [Display(Name = "Carry forward at most")]
    public decimal MaxCarryForwardDays { get; set; }

    [Display(Name = "Document needed after (days)")]
    public int? DocumentAfterDays { get; set; }

    [Display(Name = "In use")]
    public bool IsActive { get; set; } = true;
}

public record LeaveSetupDto(IReadOnlyList<LeaveTypeForm> Types, IReadOnlyList<(int GradeId, string Grade, decimal? Days)> GradeDays, int? GradeTypeId,
    string? GradeTypeName, IReadOnlyList<(int Id, DateOnly Date, string Name)> Holidays, int Year);
