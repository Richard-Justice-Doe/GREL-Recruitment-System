using System.ComponentModel.DataAnnotations;
using Grsms.Domain.Employees;
using Grsms.Domain.Recruitment;

namespace Grsms.Application.Employees;

// Phase 31 (30 November 2026, docs/43): employee movements. The rules are in MovementWorkflow (Domain) and MovementService.

/// <summary>
/// The form to raise a movement. It starts with the employee's current job; only the fields the chosen type may change
/// (<see cref="MovementWorkflow.Changes"/>) are taken from it, the rest stay as they are. No salary.
/// </summary>
public class MovementForm
{
    public int EmployeeId { get; set; }

    [Display(Name = "Type of movement")]
    public MovementType? Type { get; set; }

    [Display(Name = "New position"), StringLength(150)]
    public string? ToPositionTitle { get; set; }

    [Display(Name = "New department")]
    public int? ToDepartmentId { get; set; }

    [Display(Name = "New site")]
    public int? ToSiteId { get; set; }

    [Display(Name = "New grade")]
    public int? ToGradeId { get; set; }

    /// <summary>Empty = the Head of Department acts as line manager.</summary>
    [Display(Name = "Line manager")]
    public string? ToReportsToUserId { get; set; }

    [Display(Name = "Employment type")]
    public EmploymentType? ToEmploymentType { get; set; }

    [Display(Name = "New contract end date")]
    public DateOnly? ToContractEndDate { get; set; }

    [Display(Name = "With effect from")]
    public DateOnly? EffectiveDate { get; set; }

    /// <summary>Acting appointments only: the last day of the acting role.</summary>
    [Display(Name = "Acting until")]
    public DateOnly? EndDate { get; set; }

    [Display(Name = "Reason"), StringLength(1000)]
    public string? Reason { get; set; }

    [Display(Name = "Extra paragraph for the letter"), StringLength(2000)]
    public string? LetterNote { get; set; }
}

/// <summary>The employee the form is for, and whether a movement can be raised for them now.</summary>
public record MovementRaiseContext(int EmployeeId, string Name, string EmployeeNumber, string PositionTitle, string DepartmentName, string SiteName,
    string? GradeName, string? LineManager, EmploymentType EmploymentType, DateOnly? ContractEndDate, DateOnly CurrentSince,
    int? OpenMovementId, string? OpenMovementNumber);

/// <param name="Tab">"waiting" (for me), "open" (in approval or approved), "done" (in effect, ended, rejected, cancelled) or "all".</param>
public class MovementFilter
{
    public string Tab { get; set; } = "open";
    public int? DepartmentId { get; set; }
    public MovementType? Type { get; set; }
}

public record MovementListItemDto(int Id, string Number, string EmployeeName, string EmployeeNumber, MovementType Type, string DepartmentName,
    string Summary, DateOnly EffectiveDate, DateOnly? EndDate, MovementStatus Status, bool WaitingForMe);

/// <summary>One changed part of the job: e.g. ("Grade", "G4: Officer", "G5: Senior Officer").</summary>
public record MovementChangeDto(string Field, string From, string To);

public record MovementHistoryDto(MovementAction Action, MovementStatus FromStatus, MovementStatus ToStatus, string ActorName, string? Comments, DateTime At);

public class MovementDetailsDto
{
    public int Id { get; init; }
    public string Number { get; init; } = "";
    public int EmployeeId { get; init; }
    public string EmployeeName { get; init; } = "";
    public string EmployeeNumber { get; init; } = "";
    public MovementType Type { get; init; }
    public MovementStatus Status { get; init; }
    public string DepartmentName { get; init; } = "";
    public string FromPositionTitle { get; init; } = "";
    public IReadOnlyList<MovementChangeDto> Changes { get; init; } = [];
    public DateOnly EffectiveDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public string Reason { get; init; } = "";
    public string? LetterNote { get; init; }
    public string RaisedByName { get; init; } = "";
    public string? HodName { get; init; }
    public IReadOnlyList<MovementHistoryDto> History { get; init; } = [];

    /// <summary>The approval stages this movement goes through (stage 1 is skipped when it started at the HR Manager).</summary>
    public IReadOnlyList<MovementStatus> Stages { get; init; } = [];

    /// <summary>The employee looking at their own movement (they see it once approved, without the approvers' comments).</summary>
    public bool IsOwn { get; init; }
    public bool CanOpenEmployee { get; init; }
    public bool CanDecide { get; init; }

    /// <summary>Why the current user, who would otherwise decide this stage, may not (e.g. they raised it).</summary>
    public string? DecideBlockedReason { get; init; }
    public bool CanCancel { get; init; }
    public bool HasLetter { get; init; }
    public bool LetterFiled { get; init; }
}

public record MovementWorkItemDto(int Id, string Number, string EmployeeName, MovementType Type, MovementStatus Status, DateTime Since);

/// <summary>What the daily job did.</summary>
public record MovementRunResult(int Effected, int Ended, int Reminders);
