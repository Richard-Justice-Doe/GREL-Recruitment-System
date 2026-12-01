using System.ComponentModel.DataAnnotations;
using Grsms.Domain.Common;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;

namespace Grsms.Domain.Employees;

// Phase 31 (30 November 2026, docs/43): employee movements: promotion, transfer, acting appointment, contract renewal and
// demotion, approved by the Head of Department, the HR Manager and the Managing Director, then put into effect on their date.
// No salary is recorded (GRSMS keeps no money figures).

public enum MovementType
{
    [Display(Name = "Promotion")] Promotion,
    [Display(Name = "Transfer")] Transfer,
    [Display(Name = "Acting appointment")] ActingAppointment,
    [Display(Name = "Contract renewal")] ContractRenewal,
    [Display(Name = "Demotion")] Demotion
}

public enum MovementStatus
{
    [Display(Name = "Head of Department approval")] HodApproval,
    [Display(Name = "HR Manager approval")] HrApproval,
    [Display(Name = "MD approval")] MdApproval,

    /// <summary>Fully approved; takes effect on its effective date.</summary>
    [Display(Name = "Approved")] Approved,

    /// <summary>In the job history. For an acting appointment: acting now, until its end date.</summary>
    [Display(Name = "In effect")] Effected,

    /// <summary>An acting appointment that has ended: the previous job was restored. Final.</summary>
    [Display(Name = "Ended")] Ended,

    [Display(Name = "Rejected")] Rejected,
    [Display(Name = "Cancelled")] Cancelled
}

public enum MovementAction
{
    [Display(Name = "Raised")] Raised,
    [Display(Name = "Approved")] Approved,
    [Display(Name = "Rejected")] Rejected,
    [Display(Name = "Cancelled")] Cancelled,
    [Display(Name = "Put into effect")] Effected,
    [Display(Name = "Acting appointment ended")] ActingEnded,
    [Display(Name = "Moved on: the Head of Department left GREL")] Reassigned
}

/// <summary>
/// The rules of a movement, in one place:
///
///   Raised ─► 1. Head of Department ─► 2. HR Manager ─► 3. Managing Director ─► Approved ─(effective date)─► In effect
///                    └──────────────── reject (with a reason) ─► Rejected                    acting: ─(end date)─► Ended
///   Cancel: by whoever raised it, or an HR Manager, until it is in effect.
///
///   * Stage 1 is decided by the Head of the employee's department (when the movement was raised). When that Head raises
///     it, or the department has no Head (or the employee IS the Head), it starts at stage 2.
///   * Raised by HR (someone who approves the HR Manager stage): it starts at stage 3, the Managing Director (30 Nov 2026);
///     the Head is emailed for information.
///   * Nobody raises or decides a movement about themselves.
///   * One open movement per employee: a new one can be raised only when the last is final (an acting appointment in effect
///     counts as open until it ends).
///   * Each type changes only its own fields (<see cref="Changes"/>); salary is never recorded.
/// </summary>
public static class MovementWorkflow
{
    public static readonly IReadOnlyList<MovementStatus> ApprovalStages = [MovementStatus.HodApproval, MovementStatus.HrApproval, MovementStatus.MdApproval];

    /// <summary>Days before an acting appointment's end date when HR and the HOD are reminded.</summary>
    public const int ActingEndReminderDays = 14;

    public static string? ApproverRole(MovementStatus s) => s switch
    {
        MovementStatus.HodApproval => Roles.HeadOfDepartment,
        MovementStatus.HrApproval => Roles.HrManager,
        MovementStatus.MdApproval => Roles.ManagingDirector,
        _ => null
    };

    public static MovementStatus NextAfterApproval(MovementStatus s) => s switch
    {
        MovementStatus.HodApproval => MovementStatus.HrApproval,
        MovementStatus.HrApproval => MovementStatus.MdApproval,
        MovementStatus.MdApproval => MovementStatus.Approved,
        _ => throw new InvalidOperationException($"A movement in status {s} cannot be approved.")
    };

    public static bool IsInApproval(MovementStatus s) => ApprovalStages.Contains(s);

    /// <summary>True once nothing more can happen (an acting appointment in effect is not final: it still has to end).</summary>
    public static bool IsFinal(MovementStatus s, MovementType t) =>
        s is MovementStatus.Ended or MovementStatus.Rejected or MovementStatus.Cancelled ||
        (s == MovementStatus.Effected && t != MovementType.ActingAppointment);

    public static bool CanCancel(MovementStatus s) => IsInApproval(s) || s == MovementStatus.Approved;

    /// <summary>The parts of the job each type may change.</summary>
    public static MovementFields Changes(MovementType t) => t switch
    {
        MovementType.Promotion or MovementType.Demotion => MovementFields.Position | MovementFields.Grade | MovementFields.LineManager,
        MovementType.Transfer => MovementFields.Department | MovementFields.Site | MovementFields.LineManager | MovementFields.Position,
        MovementType.ActingAppointment => MovementFields.Position | MovementFields.Grade | MovementFields.LineManager,
        MovementType.ContractRenewal => MovementFields.ContractEnd | MovementFields.EmploymentType,
        _ => MovementFields.None
    };

    /// <summary>What the type must change for the movement to make sense (at least one of them).</summary>
    public static MovementFields MustChangeOneOf(MovementType t) => t switch
    {
        MovementType.Promotion or MovementType.Demotion => MovementFields.Position | MovementFields.Grade,
        MovementType.Transfer => MovementFields.Department | MovementFields.Site,
        MovementType.ActingAppointment => MovementFields.Position,
        MovementType.ContractRenewal => MovementFields.ContractEnd,
        _ => MovementFields.None
    };
}

[Flags]
public enum MovementFields
{
    None = 0,
    Position = 1,
    Department = 2,
    Site = 4,
    Grade = 8,
    LineManager = 16,
    EmploymentType = 32,
    ContractEnd = 64
}

/// <summary>One movement (e.g. MOV-2026-0003): the job before and after, the dates, the approvals and the letter.</summary>
public class EmployeeMovement : BaseEntity
{
    /// <summary>Reference, e.g. "MOV-2026-0001" (also the letter's reference). Unique.</summary>
    public string Number { get; set; } = string.Empty;

    public int EmployeeId { get; set; }
    public string EmployeeUserId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string EmployeeNumber { get; set; } = string.Empty;
    public MovementType Type { get; set; }

    /// <summary>The employee's department when the movement was raised: who sees it and whose Head approves it.</summary>
    public int DepartmentId { get; set; }

    // ---- The job before (when raised) ...
    public string FromPositionTitle { get; set; } = string.Empty;
    public int FromDepartmentId { get; set; }
    public int FromSiteId { get; set; }
    public int? FromGradeId { get; set; }
    public string? FromReportsToUserId { get; set; }
    public EmploymentType FromEmploymentType { get; set; }
    public DateOnly? FromContractEndDate { get; set; }

    // ---- ... and after.
    public string ToPositionTitle { get; set; } = string.Empty;
    public int ToDepartmentId { get; set; }
    public int ToSiteId { get; set; }
    public int? ToGradeId { get; set; }
    public string? ToReportsToUserId { get; set; }
    public EmploymentType ToEmploymentType { get; set; }
    public DateOnly? ToContractEndDate { get; set; }

    public DateOnly EffectiveDate { get; set; }

    /// <summary>Acting appointments only: the last day of the acting role.</summary>
    public DateOnly? EndDate { get; set; }

    public string Reason { get; set; } = string.Empty;

    /// <summary>Optional extra paragraph for the letter (conditions, handover, ...).</summary>
    public string? LetterNote { get; set; }

    public MovementStatus Status { get; set; }
    public DateTime StatusChangedAt { get; set; }
    public string RaisedByUserId { get; set; } = string.Empty;

    /// <summary>The Head who decides stage 1 (null when the movement started at the HR Manager).</summary>
    public string? HodUserId { get; set; }

    /// <summary>When the letter was filed in the personnel file (null for staff without a file: the letter is still on the movement).</summary>
    public int? PersonnelFileDocumentId { get; set; }

    public Guid Version { get; set; } = Guid.NewGuid();
    public ICollection<EmployeeMovementAction> Actions { get; set; } = new List<EmployeeMovementAction>();

    public void RecordStep(MovementAction action, MovementStatus newStatus, string? actorUserId, string actorName, string? comments, DateTime now)
    {
        Actions.Add(new EmployeeMovementAction
        {
            Action = action, FromStatus = Status, ToStatus = newStatus, ActorUserId = actorUserId, ActorName = actorName, Comments = comments, ActionAt = now
        });
        if (newStatus != Status) StatusChangedAt = now;
        Status = newStatus;
        Version = Guid.NewGuid();
    }
}

/// <summary>One line of a movement's history. Never edited. The actor is empty for steps taken by the daily job.</summary>
public class EmployeeMovementAction : BaseEntity
{
    public int EmployeeMovementId { get; set; }
    public MovementAction Action { get; set; }
    public MovementStatus FromStatus { get; set; }
    public MovementStatus ToStatus { get; set; }
    public string? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string? Comments { get; set; }
    public DateTime ActionAt { get; set; }
}
