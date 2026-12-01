using System.ComponentModel.DataAnnotations;
using Grsms.Domain.Common;
using Grsms.Domain.Security;

namespace Grsms.Domain.Employees;

// Phase 33 (1 December 2026, docs/44): separations: an employee leaves GREL (resignation, retirement, end of contract,
// dismissal, redundancy, death). Approved like a movement (Head of Department, HR Manager, Managing Director, with the
// same skips), an exit checklist is worked through, and the day after the last working day the employee becomes
// "Separated" and their account can no longer sign in. Switched on by the Super Admin (Modules in use).

public enum SeparationType
{
    [Display(Name = "Resignation")] Resignation,
    [Display(Name = "Retirement")] Retirement,
    [Display(Name = "End of contract")] EndOfContract,
    [Display(Name = "Dismissal")] Dismissal,
    [Display(Name = "Redundancy")] Redundancy,
    [Display(Name = "Death")] Death
}

/// <summary>Why someone resigned (resignations only): for the "% resignation" figures and exit trends.</summary>
public enum ResignationReason
{
    [Display(Name = "Better job offer")] BetterOffer,
    [Display(Name = "Pay and benefits")] PayAndBenefits,
    [Display(Name = "Career growth")] CareerGrowth,
    [Display(Name = "Relocation")] Relocation,
    [Display(Name = "Further studies")] FurtherStudies,
    [Display(Name = "Personal or family reasons")] Personal,
    [Display(Name = "Health")] Health,
    [Display(Name = "Working conditions")] WorkingConditions,
    [Display(Name = "Other")] Other
}

public enum SeparationStatus
{
    [Display(Name = "Head of Department approval")] HodApproval,
    [Display(Name = "HR Manager approval")] HrApproval,
    [Display(Name = "MD approval")] MdApproval,

    /// <summary>Fully approved; the exit checklist is worked through until the last working day.</summary>
    [Display(Name = "Approved: serving notice")] Approved,

    /// <summary>The day after the last working day: the employee is Separated. Final.</summary>
    [Display(Name = "Left GREL")] Completed,

    [Display(Name = "Rejected")] Rejected,
    [Display(Name = "Withdrawn or cancelled")] Cancelled
}

public enum SeparationAction
{
    [Display(Name = "Raised")] Raised,
    [Display(Name = "Approved")] Approved,
    [Display(Name = "Rejected")] Rejected,
    [Display(Name = "Withdrawn or cancelled")] Cancelled,
    [Display(Name = "Exit checklist updated")] ChecklistUpdated,
    [Display(Name = "Left GREL")] Completed,
    [Display(Name = "Moved on: the Head of Department left GREL")] Reassigned
}

/// <summary>
/// The rules of a separation, in one place:
///
///   Raised ─► 1. Head of Department ─► 2. HR Manager ─► 3. Managing Director ─► Approved ─(day after last working day)─► Left GREL
///                    └──────────────── reject (with a reason) ─► Rejected
///   Withdraw / cancel: whoever raised it (an employee withdraws their resignation), or an HR Manager, until it is completed.
///
///   * Like movements, the stages up to and including the raiser's own are skipped: raised by the Head → HR → MD; raised by
///     HR (HR Manager or HR Administrator) → MD. An employee's own resignation goes through all three (stage 1 skipped when
///     the department has no Head or they are the Head).
///   * An employee may raise only their own RESIGNATION. Nobody else raises or decides one about themselves.
///   * One open separation per employee.
/// </summary>
public static class SeparationWorkflow
{
    public static readonly IReadOnlyList<SeparationStatus> ApprovalStages = [SeparationStatus.HodApproval, SeparationStatus.HrApproval, SeparationStatus.MdApproval];

    public static string? ApproverRole(SeparationStatus s) => s switch
    {
        SeparationStatus.HodApproval => Roles.HeadOfDepartment,
        SeparationStatus.HrApproval => Roles.HrManager,
        SeparationStatus.MdApproval => Roles.ManagingDirector,
        _ => null
    };

    public static SeparationStatus NextAfterApproval(SeparationStatus s) => s switch
    {
        SeparationStatus.HodApproval => SeparationStatus.HrApproval,
        SeparationStatus.HrApproval => SeparationStatus.MdApproval,
        SeparationStatus.MdApproval => SeparationStatus.Approved,
        _ => throw new InvalidOperationException($"A separation in status {s} cannot be approved.")
    };

    public static bool IsInApproval(SeparationStatus s) => ApprovalStages.Contains(s);
    public static bool IsFinal(SeparationStatus s) => s is SeparationStatus.Completed or SeparationStatus.Rejected or SeparationStatus.Cancelled;
    public static bool CanCancel(SeparationStatus s) => IsInApproval(s) || s == SeparationStatus.Approved;

    /// <summary>The employee receives a letter (everything except a death).</summary>
    public static bool HasLetter(SeparationType t) => t != SeparationType.Death;

    /// <summary>The exit checklist created when a separation is fully approved (HR ticks each item).</summary>
    public static readonly IReadOnlyList<string> ChecklistItems =
    [
        "Handover of work and documents to the Head of Department",
        "Company property returned (ID card, keys, laptop, phone, PPE, vehicle)",
        "IT accounts and building access closed",
        "Exit interview held",
        "Final entitlements passed to payroll and finance",
        "Clearance certificate issued"
    ];
}

/// <summary>One separation (e.g. SEP-2026-0002): who leaves, why, when, the approvals, the exit checklist and the letter.</summary>
public class Separation : BaseEntity
{
    /// <summary>Reference, e.g. "SEP-2026-0001" (also the letter's reference). Unique.</summary>
    public string Number { get; set; } = string.Empty;

    public int EmployeeId { get; set; }
    public string EmployeeUserId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string EmployeeNumber { get; set; } = string.Empty;
    public string PositionTitle { get; set; } = string.Empty;

    /// <summary>The employee's department when it was raised: who sees it and whose Head approves it.</summary>
    public int DepartmentId { get; set; }

    public SeparationType Type { get; set; }

    /// <summary>Resignations only.</summary>
    public ResignationReason? ResignationReason { get; set; }

    /// <summary>When notice was given (or, for a death, the date of death).</summary>
    public DateOnly NoticeDate { get; set; }

    /// <summary>The last day at work; the employee is Separated from the next day.</summary>
    public DateOnly LastWorkingDay { get; set; }

    public string Reason { get; set; } = string.Empty;

    /// <summary>Optional extra paragraph for the letter.</summary>
    public string? LetterNote { get; set; }

    /// <summary>HR's view: would GREL employ this person again? Null = not said.</summary>
    public bool? EligibleForRehire { get; set; }

    public SeparationStatus Status { get; set; }
    public DateTime StatusChangedAt { get; set; }
    public string RaisedByUserId { get; set; } = string.Empty;

    /// <summary>The Head who decides stage 1 (null when it started later).</summary>
    public string? HodUserId { get; set; }

    public int? PersonnelFileDocumentId { get; set; }

    public Guid Version { get; set; } = Guid.NewGuid();
    public ICollection<SeparationActionLog> Actions { get; set; } = new List<SeparationActionLog>();
    public ICollection<SeparationChecklistItem> Checklist { get; set; } = new List<SeparationChecklistItem>();

    public void RecordStep(SeparationAction action, SeparationStatus newStatus, string? actorUserId, string actorName, string? comments, DateTime now)
    {
        Actions.Add(new SeparationActionLog
        {
            Action = action, FromStatus = Status, ToStatus = newStatus, ActorUserId = actorUserId, ActorName = actorName, Comments = comments, ActionAt = now
        });
        if (newStatus != Status) StatusChangedAt = now;
        Status = newStatus;
        Version = Guid.NewGuid();
    }
}

/// <summary>One line of a separation's history. Never edited. The actor is empty for steps taken by the daily job.</summary>
public class SeparationActionLog : BaseEntity
{
    public int SeparationId { get; set; }
    public SeparationAction Action { get; set; }
    public SeparationStatus FromStatus { get; set; }
    public SeparationStatus ToStatus { get; set; }
    public string? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string? Comments { get; set; }
    public DateTime ActionAt { get; set; }
}

/// <summary>One item of the exit checklist, ticked by HR.</summary>
public class SeparationChecklistItem : BaseEntity
{
    public int SeparationId { get; set; }
    public int SortOrder { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime? DoneAt { get; set; }
    public string? DoneByName { get; set; }
    public string? Note { get; set; }
}
