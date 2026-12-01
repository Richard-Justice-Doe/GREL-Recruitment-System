using System.ComponentModel.DataAnnotations;
using Grsms.Domain.Employees;

namespace Grsms.Application.Employees;

// Phase 33 (1 December 2026, docs/44): separations. The rules are in SeparationWorkflow (Domain) and SeparationService.

/// <summary>The form to record a separation, or (for the employee themselves) to hand in a resignation.</summary>
public class SeparationForm
{
    public int EmployeeId { get; set; }

    [Display(Name = "Type of separation")]
    public SeparationType? Type { get; set; }

    [Display(Name = "Main reason for leaving")]
    public ResignationReason? ResignationReason { get; set; }

    [Display(Name = "Notice given on")]
    public DateOnly? NoticeDate { get; set; }

    [Display(Name = "Last working day")]
    public DateOnly? LastWorkingDay { get; set; }

    [Display(Name = "Details"), StringLength(1000)]
    public string? Reason { get; set; }

    [Display(Name = "Extra paragraph for the letter"), StringLength(2000)]
    public string? LetterNote { get; set; }

    [Display(Name = "Would GREL employ them again?")]
    public bool? EligibleForRehire { get; set; }
}

/// <summary>The employee the form is for.</summary>
public record SeparationRaiseContext(int EmployeeId, string Name, string EmployeeNumber, string PositionTitle, string DepartmentName,
    DateOnly HireDate, string EmploymentType, DateOnly? ContractEndDate, bool IsSelf, int? OpenSeparationId, string? OpenSeparationNumber);

/// <param name="Tab">"waiting" (for me), "open" (in approval or serving notice), "done" (left, rejected, cancelled) or "all".</param>
public class SeparationFilter
{
    public string Tab { get; set; } = "open";
    public int? DepartmentId { get; set; }
    public SeparationType? Type { get; set; }
}

public record SeparationListItemDto(int Id, string Number, string EmployeeName, string EmployeeNumber, string PositionTitle, string DepartmentName,
    SeparationType Type, DateOnly LastWorkingDay, SeparationStatus Status, bool WaitingForMe, int ChecklistDone, int ChecklistTotal);

public record SeparationHistoryDto(SeparationAction Action, SeparationStatus FromStatus, SeparationStatus ToStatus, string ActorName, string? Comments, DateTime At);

public record SeparationChecklistDto(int Id, string Title, bool Done, DateTime? DoneAt, string? DoneByName, string? Note);

public class SeparationDetailsDto
{
    public int Id { get; init; }
    public string Number { get; init; } = "";
    public int EmployeeId { get; init; }
    public string EmployeeName { get; init; } = "";
    public string EmployeeNumber { get; init; } = "";
    public string PositionTitle { get; init; } = "";
    public string DepartmentName { get; init; } = "";
    public SeparationType Type { get; init; }
    public ResignationReason? ResignationReason { get; init; }
    public SeparationStatus Status { get; init; }
    public DateOnly NoticeDate { get; init; }
    public DateOnly LastWorkingDay { get; init; }
    public string Reason { get; init; } = "";
    public string? LetterNote { get; init; }
    public bool? EligibleForRehire { get; init; }
    public string RaisedByName { get; init; } = "";
    public string? HodName { get; init; }
    public IReadOnlyList<SeparationHistoryDto> History { get; init; } = [];
    public IReadOnlyList<SeparationChecklistDto> Checklist { get; init; } = [];
    public IReadOnlyList<SeparationStatus> Stages { get; init; } = [];

    /// <summary>The employee looking at their own separation.</summary>
    public bool IsOwn { get; init; }
    public bool CanOpenEmployee { get; init; }
    public bool CanDecide { get; init; }
    public string? DecideBlockedReason { get; init; }
    public bool CanCancel { get; init; }

    /// <summary>The employee withdrawing their own resignation (before it is completed).</summary>
    public bool CanWithdraw { get; init; }
    public bool CanTickChecklist { get; init; }
    public bool HasLetter { get; init; }
    public bool LetterFiled { get; init; }
}

public record SeparationWorkItemDto(int Id, string Number, string EmployeeName, SeparationType Type, SeparationStatus Status, DateTime Since);

/// <summary>What the daily job did.</summary>
public record SeparationRunResult(int Completed);
