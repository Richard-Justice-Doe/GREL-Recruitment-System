using System.Globalization;
using System.Net;
using Grsms.Application.Common;
using Grsms.Application.Common.Interfaces;
using Grsms.Application.Notifications;
using Grsms.Application.Onboarding;
using Grsms.Application.Users;
using Grsms.Domain.Employees;
using Grsms.Domain.Onboarding;
using Grsms.Domain.Organization;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;
using Grsms.Domain.Settings;
using Microsoft.Extensions.Logging;
using static Grsms.Application.Common.Text;

namespace Grsms.Application.Employees;

/// <summary>
/// Phase 31 (30 November 2026, docs/43): employee movements: promotion, transfer, acting appointment, contract renewal and
/// demotion. The rules of the workflow are in <see cref="MovementWorkflow"/>.
///
/// WHO MAY DO WHAT (checked here, on the server):
///   * Raise   : "Raise movements". With "See all departments" for anyone; a Head of Department for their own departments.
///               Never for oneself, never for someone who has left, and only when the employee has no open movement.
///   * Decide  : stage 1 the Head of the employee's department (recorded when raised), stage 2 "Approve movements (HR
///               Manager)", stage 3 "Approve movements (Managing Director)". Nobody decides a movement about themselves,
///               one they raised, or a second stage of the same movement.
///   * Cancel  : whoever raised it, or an HR Manager, until it is in effect.
///   * See     : "Open movements" with "See all departments": every movement; Heads of Department: their departments'
///               (both sides of a transfer); whoever raised or decides it; the employee their own, once fully approved.
/// When the Managing Director approves, the letter is filed in the personnel file. On the effective date (at once if it has
/// passed) the job history gets a new line, never an edited one; an acting appointment is undone the day after its end date.
/// </summary>
public class MovementService(
    IRepository<EmployeeMovement> movements,
    IRepository<EmployeeMovementAction> steps,
    IRepository<Employee> employees,
    IRepository<EmployeeAssignment> assignments,
    IRepository<Department> departments,
    IRepository<Site> sites,
    IRepository<Grade> grades,
    IEmployeeAccounts accounts,
    IUserDirectory users,
    INumberGenerator numbers,
    IUnitOfWork unitOfWork,
    ICurrentUserService me,
    AccessScope scope,
    WorkflowMailer mailer,
    INotificationCenter notifications,
    IAppLinks links,
    PersonnelFileService personnelFiles,
    Settings.ISettingsStore settings,
    ILogger<MovementService> logger,
    Leave.LeaveEntitlements leaveDays)
{
    private const string ConflictMessage = "Someone else updated this movement at the same moment. Please reload the page and try again.";
    private const string LetterSource = "MovementLetter";
    private static readonly CultureInfo Gb = CultureInfo.GetCultureInfo("en-GB");
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>A movement may take effect at most a year ahead.</summary>
    public const int MaxDaysAhead = 365;

    /// <summary>An acting appointment lasts at most 12 months.</summary>
    public const int MaxActingMonths = 12;

    /// <summary>1 Dec 2026: the Super Admin's switch (System settings → Modules in use). Off: no menu, tasks, raising or deciding.</summary>
    public bool IsOn => settings.GetBool(SettingCatalogue.MovementsModule);

    private bool MayViewAll => me.HasPermission(Permissions.ViewMovements) && me.HasPermission(Permissions.SeeAllDepartments);
    public bool MayRaise => IsOn && me.HasPermission(Permissions.RaiseMovements);
    private bool MayApproveHr => me.HasPermission(Permissions.ApproveMovementsHr);
    private bool MayApproveMd => me.HasPermission(Permissions.ApproveMovementsMd);

    /// <summary>1 Dec 2026: raised by HR (an HR Manager or HR Administrator): goes straight to the Managing Director.</summary>
    private bool RaisedByHr => MayApproveHr || me.IsInRole(Roles.HrAdministrator);

    /// <summary>Whether the Movements page is of any use to the current user (for the menu).</summary>
    public bool MayUse => IsOn && (me.HasPermission(Permissions.ViewMovements) || MayRaise || MayApproveHr || MayApproveMd);

    // ===================================================================== Raising

    /// <summary>The employee's current job, for the raise form; null when the current user may not raise a movement for them.</summary>
    public async Task<MovementRaiseContext?> RaiseContextAsync(int employeeId, CancellationToken ct = default)
    {
        if (await employees.GetByIdAsync(employeeId, ct) is not { } e || await RaiseProblemAsync(e, ct) is not null) return null;
        var (deptNames, siteNames, gradeNames) = await NamesAsync(ct);
        var name = (await users.GetDisplayNamesAsync([e.UserId], ct)).GetValueOrDefault(e.UserId, e.EmployeeNumber);
        var manager = e.ReportsToUserId is { } m ? (await users.GetDisplayNamesAsync([m], ct)).GetValueOrDefault(m) : null;
        var since = (await assignments.ListAsync(a => a.EmployeeId == e.Id && a.EffectiveTo == null, ct)).Select(a => a.EffectiveFrom).DefaultIfEmpty(e.HireDate).Max();
        var open = await OpenMovementAsync(e.Id, ct);
        return new MovementRaiseContext(e.Id, name, e.EmployeeNumber, e.PositionTitle, deptNames.GetValueOrDefault(e.DepartmentId, ""),
            siteNames.GetValueOrDefault(e.SiteId, ""), e.GradeId is { } g ? gradeNames.GetValueOrDefault(g) : null, manager, e.EmploymentType,
            e.ContractEndDate, since, open?.Id, open?.Number);
    }

    /// <summary>The raise form, filled in with the current job.</summary>
    public async Task<MovementForm?> GetRaiseFormAsync(int employeeId, MovementType? type, CancellationToken ct = default)
    {
        if (await employees.GetByIdAsync(employeeId, ct) is not { } e || await RaiseProblemAsync(e, ct) is not null) return null;
        return new MovementForm
        {
            EmployeeId = e.Id, Type = type, ToPositionTitle = e.PositionTitle, ToDepartmentId = e.DepartmentId, ToSiteId = e.SiteId, ToGradeId = e.GradeId,
            ToReportsToUserId = e.ReportsToUserId, ToEmploymentType = e.EmploymentType, ToContractEndDate = e.ContractEndDate,
            EffectiveDate = Today
        };
    }

    /// <summary>Whether the current user may raise a movement for this employee (for the button on the employee page).</summary>
    public async Task<bool> CanRaiseForAsync(int employeeId, CancellationToken ct = default) =>
        MayRaise && await employees.GetByIdAsync(employeeId, ct) is { } e && await RaiseProblemAsync(e, ct) is null;

    /// <summary>Why the current user may not raise a movement for <paramref name="e"/>, or null.</summary>
    private async Task<string?> RaiseProblemAsync(Employee e, CancellationToken ct)
    {
        if (!MayRaise || me.UserId is null) return "You may not raise movements.";
        if (!scope.SeesAllDepartments && !(await scope.HodDepartmentIdsAsync(ct)).Contains(e.DepartmentId))
            return "You may raise movements only for the departments you head.";
        if (e.UserId == me.UserId) return "You cannot raise a movement for yourself.";
        if (e.Status == EmployeeStatus.Separated) return "This employee has left GREL.";
        return null;
    }

    private async Task<EmployeeMovement?> OpenMovementAsync(int employeeId, CancellationToken ct) =>
        (await movements.ListAsync(m => m.EmployeeId == employeeId, ct)).FirstOrDefault(m => !MovementWorkflow.IsFinal(m.Status, m.Type));

    public async Task<Result<int>> RaiseAsync(MovementForm form, CancellationToken ct = default)
    {
        if (await employees.GetByIdAsync(form.EmployeeId, ct) is not { } e) return Result.Failure<int>("Employee not found.");
        if (await RaiseProblemAsync(e, ct) is { } problem) return Result.Failure<int>(problem);
        if (await OpenMovementAsync(e.Id, ct) is { } open)
            return Result.Failure<int>($"{open.Number} ({EnumText.Label(open.Type).ToLowerInvariant()}) is still open for this employee. It must be finished, rejected or cancelled first.");
        if (form.Type is not { } type || !Enum.IsDefined(type)) return Result.Failure<int>("Choose the type of movement.");

        var m = new EmployeeMovement
        {
            EmployeeId = e.Id, EmployeeUserId = e.UserId, EmployeeNumber = e.EmployeeNumber, Type = type, DepartmentId = e.DepartmentId,
            FromPositionTitle = e.PositionTitle, FromDepartmentId = e.DepartmentId, FromSiteId = e.SiteId, FromGradeId = e.GradeId,
            FromReportsToUserId = e.ReportsToUserId, FromEmploymentType = e.EmploymentType, FromContractEndDate = e.ContractEndDate
        };
        // What the type may change comes from the form; the rest of the job stays as it is.
        var may = MovementWorkflow.Changes(type);
        bool May(MovementFields f) => may.HasFlag(f);
        m.ToPositionTitle = May(MovementFields.Position) ? Collapse(form.ToPositionTitle) : e.PositionTitle;
        m.ToDepartmentId = May(MovementFields.Department) ? form.ToDepartmentId ?? 0 : e.DepartmentId;
        m.ToSiteId = May(MovementFields.Site) ? form.ToSiteId ?? 0 : e.SiteId;
        m.ToGradeId = May(MovementFields.Grade) ? form.ToGradeId : e.GradeId;
        m.ToReportsToUserId = May(MovementFields.LineManager) ? Clean(form.ToReportsToUserId) : e.ReportsToUserId;
        m.ToEmploymentType = May(MovementFields.EmploymentType) ? form.ToEmploymentType ?? e.EmploymentType : e.EmploymentType;
        m.ToContractEndDate = May(MovementFields.ContractEnd) ? (m.ToEmploymentType == EmploymentType.Permanent ? null : form.ToContractEndDate) : e.ContractEndDate;

        var errors = new List<string>();
        if (m.ToPositionTitle.Length is 0 or > 150) errors.Add("Enter the position (150 characters at most).");
        if (m.ToDepartmentId != e.DepartmentId && await departments.GetByIdAsync(m.ToDepartmentId, ct) is not { IsActive: true }) errors.Add("Choose an active department.");
        if (m.ToSiteId != e.SiteId && await sites.GetByIdAsync(m.ToSiteId, ct) is not { IsActive: true }) errors.Add("Choose an active site.");
        if (m.ToGradeId is { } g && g != e.GradeId && await grades.GetByIdAsync(g, ct) is not { IsActive: true }) errors.Add("Choose an active grade.");
        if (!Enum.IsDefined(m.ToEmploymentType)) errors.Add("Choose the employment type.");
        if (m.ToReportsToUserId is { } boss && boss != e.ReportsToUserId)
        {
            if (boss == e.UserId) errors.Add("An employee cannot report to themselves.");
            else if (!await users.IsActiveStaffAsync(boss, ct)) errors.Add("The line manager must be an active member of staff.");
        }

        var since = (await assignments.ListAsync(a => a.EmployeeId == e.Id && a.EffectiveTo == null, ct)).Select(a => a.EffectiveFrom).DefaultIfEmpty(e.HireDate).Max();
        if (form.EffectiveDate is not { } effective) errors.Add("Enter the date the movement takes effect.");
        else
        {
            if (effective < since) errors.Add($"The movement cannot take effect before the current job details ({since.ToString("d MMM yyyy", Gb)}).");
            if (effective > Today.AddDays(MaxDaysAhead)) errors.Add("The movement can take effect at most a year from today.");
            if (type == MovementType.ActingAppointment)
            {
                if (form.EndDate is not { } end || end <= effective) errors.Add("Enter the last day of the acting appointment, after its start.");
                else if (end > effective.AddMonths(MaxActingMonths)) errors.Add($"An acting appointment lasts at most {MaxActingMonths} months.");
            }
            if (type == MovementType.ContractRenewal && m.ToEmploymentType != EmploymentType.Permanent)
            {
                if (m.ToContractEndDate is not { } newEnd || newEnd <= effective) errors.Add("Enter the new contract end date, after the date the renewal takes effect.");
                else if (e.ContractEndDate is { } oldEnd && newEnd <= oldEnd) errors.Add($"The new contract end date must be after the current one ({oldEnd.ToString("d MMM yyyy", Gb)}).");
            }
        }
        var reason = Clean(form.Reason);
        if (reason is null || reason.Length is < 10 or > 1000) errors.Add("Give the reason for the movement (10 to 1000 characters).");
        var note = Clean(form.LetterNote);
        if (note?.Length > 2000) errors.Add("Keep the extra paragraph for the letter to 2000 characters.");
        if (errors.Count == 0 && ChangedFields(m) is var changed && (changed & MovementWorkflow.MustChangeOneOf(type)) == 0)
            errors.Add(type switch
            {
                MovementType.Promotion or MovementType.Demotion => "Change the position or the grade.",
                MovementType.Transfer => "Choose a different department or site.",
                MovementType.ActingAppointment => "Enter the position the employee will act in.",
                _ => "Change the contract end date (or make the contract permanent)."
            });
        if (errors.Count > 0) return Result.Failure<int>([.. errors]);

        var now = DateTime.UtcNow;
        var hod = (await departments.GetByIdAsync(e.DepartmentId, ct))?.HeadOfDepartmentUserId;
        // 30 Nov 2026: the stages up to and including the raiser's own are skipped. Raised by the Head: HR → MD.
        // Raised by HR (an HR Manager or HR Administrator, 1 Dec 2026): straight to the MD; the Head is told for information.
        var byHr = RaisedByHr;
        var startsAtHod = !byHr && hod is not null && hod != e.UserId && hod != me.UserId;
        var n = await numbers.NextAsync($"MOV-{now.Year}", ct);
        m.Number = $"MOV-{now.Year}-{n:0000}";
        m.EmployeeName = (await users.GetDisplayNamesAsync([e.UserId], ct)).GetValueOrDefault(e.UserId, e.EmployeeNumber);
        m.EffectiveDate = form.EffectiveDate!.Value;
        m.EndDate = type == MovementType.ActingAppointment ? form.EndDate : null;
        (m.Reason, m.LetterNote, m.RaisedByUserId, m.HodUserId) = (reason!, note, me.UserId!, startsAtHod ? hod : null);
        m.Status = byHr ? MovementStatus.MdApproval : startsAtHod ? MovementStatus.HodApproval : MovementStatus.HrApproval;
        m.StatusChangedAt = now;
        m.RecordStep(MovementAction.Raised, m.Status, me.UserId, scope.UserName, null, now);
        movements.Add(m);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return Result.Failure<int>([.. saved.Errors]);

        await TellApproverAsync(m, ct);
        if (byHr && hod is not null && hod != e.UserId && hod != me.UserId)
            await mailer.ToUserAsync(hod, $"Movement {m.Number} raised by HR",
                $"HR raised a {E(EnumText.Label(m.Type).ToLowerInvariant())} for <b>{E(m.EmployeeName)}</b> ({E(m.EmployeeNumber)}), " +
                $"with effect from {m.EffectiveDate.ToString("d MMMM yyyy", Gb)}. It goes straight to the Managing Director; this is for your information.",
                links.Movement(m.Id), "Open the movement", ct);
        return Result.Success(m.Id);
    }

    // ===================================================================== Reading

    private async Task<Func<EmployeeMovement, bool>> VisibleAsync(CancellationToken ct)
    {
        if (me.UserId is not { } uid || !IsOn) return _ => false; // switched off: nothing is seen, so nothing can be decided
        // One's own movement: only once fully approved, even for HR and Heads of Department (1 Dec 2026).
        if (MayViewAll) return m => m.EmployeeUserId == uid ? IsApproved(m.Status) : true;
        var hodDepts = await scope.HodDepartmentIdsAsync(ct);
        var approveHr = MayApproveHr;
        var approveMd = MayApproveMd;
        return m => m.EmployeeUserId == uid ? IsApproved(m.Status)
                    : hodDepts.Contains(m.DepartmentId) || hodDepts.Contains(m.ToDepartmentId) || m.RaisedByUserId == uid || m.HodUserId == uid
                      || (approveHr && m.Status == MovementStatus.HrApproval) || (approveMd && m.Status == MovementStatus.MdApproval);
    }

    private static bool IsApproved(MovementStatus s) => s is MovementStatus.Approved or MovementStatus.Effected or MovementStatus.Ended;

    public async Task<IReadOnlyList<MovementListItemDto>> SearchAsync(MovementFilter filter, CancellationToken ct = default)
    {
        var visible = await VisibleAsync(ct);
        IEnumerable<EmployeeMovement> q = (await movements.ListAsync(ct: ct)).Where(visible);
        if (filter.DepartmentId is { } dep) q = q.Where(m => m.DepartmentId == dep || m.ToDepartmentId == dep);
        if (filter.Type is { } type) q = q.Where(m => m.Type == type);
        var list = q.ToList();
        var waiting = new HashSet<int>();
        foreach (var m in list.Where(m => MovementWorkflow.IsInApproval(m.Status)))
            if (await DecideProblemAsync(m, ct) is null) waiting.Add(m.Id);
        list = filter.Tab switch
        {
            "waiting" => list.Where(m => waiting.Contains(m.Id)).ToList(),
            "open" => list.Where(m => MovementWorkflow.IsInApproval(m.Status) || m.Status == MovementStatus.Approved ||
                                      (m.Status == MovementStatus.Effected && m.Type == MovementType.ActingAppointment)).ToList(),
            "done" => list.Where(m => MovementWorkflow.IsFinal(m.Status, m.Type)).ToList(),
            _ => list
        };
        var (deptNames, siteNames, gradeNames) = await NamesAsync(ct);
        return list.OrderByDescending(m => waiting.Contains(m.Id)).ThenByDescending(m => m.StatusChangedAt)
            .Select(m => new MovementListItemDto(m.Id, m.Number, m.EmployeeName, m.EmployeeNumber, m.Type, deptNames.GetValueOrDefault(m.DepartmentId, ""),
                Summary(m, deptNames, siteNames, gradeNames), m.EffectiveDate, m.EndDate, m.Status, waiting.Contains(m.Id)))
            .ToList();
    }

    /// <summary>The movements of one employee shown on their record (what the current user may see), newest first.</summary>
    public async Task<IReadOnlyList<MovementListItemDto>> ForEmployeeAsync(int employeeId, CancellationToken ct = default)
    {
        var visible = await VisibleAsync(ct);
        var list = (await movements.ListAsync(m => m.EmployeeId == employeeId, ct)).Where(visible).ToList();
        if (list.Count == 0) return [];
        var (deptNames, siteNames, gradeNames) = await NamesAsync(ct);
        return list.OrderByDescending(m => m.EffectiveDate).ThenByDescending(m => m.Id)
            .Select(m => new MovementListItemDto(m.Id, m.Number, m.EmployeeName, m.EmployeeNumber, m.Type, deptNames.GetValueOrDefault(m.DepartmentId, ""),
                Summary(m, deptNames, siteNames, gradeNames), m.EffectiveDate, m.EndDate, m.Status, false))
            .ToList();
    }

    /// <summary>The approvals waiting for me (for My tasks and the Action Center), oldest first.</summary>
    public async Task<IReadOnlyList<MovementWorkItemDto>> MyWorkAsync(CancellationToken ct = default)
    {
        if (me.UserId is not { } uid || !IsOn) return [];
        var open = await movements.ListAsync(m => (m.Status == MovementStatus.HodApproval && m.HodUserId == uid)
                                                  || (m.Status == MovementStatus.HrApproval && MayApproveHr)
                                                  || (m.Status == MovementStatus.MdApproval && MayApproveMd), ct);
        var work = new List<MovementWorkItemDto>();
        foreach (var m in open)
            if (await DecideProblemAsync(m, ct) is null) work.Add(new(m.Id, m.Number, m.EmployeeName, m.Type, m.Status, m.StatusChangedAt));
        return work.OrderBy(w => w.Since).ToList();
    }

    public async Task<MovementDetailsDto?> GetAsync(int id, CancellationToken ct = default)
    {
        if (await movements.GetByIdAsync(id, ct) is not { } m || !(await VisibleAsync(ct))(m)) return null;
        var own = m.EmployeeUserId == me.UserId;
        var history = (await steps.ListAsync(s => s.EmployeeMovementId == m.Id, ct)).OrderBy(s => s.ActionAt).ThenBy(s => s.Id).ToList();
        var names = await users.GetDisplayNamesAsync(new[] { m.RaisedByUserId, m.HodUserId, m.FromReportsToUserId, m.ToReportsToUserId }.OfType<string>().Distinct(), ct);
        var (deptNames, siteNames, gradeNames) = await NamesAsync(ct);
        var decideProblem = MovementWorkflow.IsInApproval(m.Status) ? await DecideProblemAsync(m, ct) : "";
        var wouldDecide = MovementWorkflow.IsInApproval(m.Status) && IsStageApprover(m);
        var employee = await employees.GetByIdAsync(m.EmployeeId, ct);
        var canOpenEmployee = employee is not null && me.HasPermission(Permissions.ViewEmployees) &&
                              (scope.SeesAllDepartments || (await scope.HodDepartmentIdsAsync(ct)).Contains(employee.DepartmentId) || own);

        return new MovementDetailsDto
        {
            Id = m.Id, Number = m.Number, EmployeeId = m.EmployeeId, EmployeeName = m.EmployeeName, EmployeeNumber = m.EmployeeNumber, Type = m.Type,
            Status = m.Status, DepartmentName = deptNames.GetValueOrDefault(m.DepartmentId, ""), FromPositionTitle = m.FromPositionTitle,
            Changes = Changes(m, deptNames, siteNames, gradeNames, names), EffectiveDate = m.EffectiveDate, EndDate = m.EndDate,
            Reason = m.Reason, LetterNote = m.LetterNote, RaisedByName = names.GetValueOrDefault(m.RaisedByUserId, "?"),
            HodName = m.HodUserId is { } h ? names.GetValueOrDefault(h) : null,
            History = history.Select(s => new MovementHistoryDto(s.Action, s.FromStatus, s.ToStatus, s.ActorName, own ? null : s.Comments, s.ActionAt)).ToList(),
            Stages = m.HodUserId is null ? [MovementStatus.HrApproval, MovementStatus.MdApproval] : MovementWorkflow.ApprovalStages,
            IsOwn = own, CanOpenEmployee = canOpenEmployee,
            CanDecide = decideProblem is null,
            DecideBlockedReason = wouldDecide ? decideProblem : null,
            CanCancel = !own && MovementWorkflow.CanCancel(m.Status) && (m.RaisedByUserId == me.UserId || MayApproveHr),
            HasLetter = IsApproved(m.Status), LetterFiled = m.PersonnelFileDocumentId is not null
        };
    }

    /// <summary>The movement letter (approved movements): as filed in the personnel file, or built from the movement.</summary>
    public async Task<FiledLetterDto?> GetLetterAsync(int id, CancellationToken ct = default)
    {
        if (await movements.GetByIdAsync(id, ct) is not { } m || !IsApproved(m.Status) || !(await VisibleAsync(ct))(m)) return null;
        if (m.PersonnelFileDocumentId is { } docId && await personnelFiles.GetLetterUncheckedAsync(docId, ct) is { } filed) return filed;
        var approval = (await steps.ListAsync(s => s.EmployeeMovementId == m.Id && s.ToStatus == MovementStatus.Approved, ct)).FirstOrDefault();
        return new FiledLetterDto(0, "", m.EmployeeName, LetterTitle(m), await LetterHtmlAsync(m, approval?.ActorName ?? "", approval?.ActionAt ?? m.StatusChangedAt, ct),
            approval?.ActionAt ?? m.StatusChangedAt);
    }

    // ===================================================================== Deciding

    /// <summary>True when the current user is the approver of the movement's current stage (before the other checks).</summary>
    private bool IsStageApprover(EmployeeMovement m) => m.Status switch
    {
        MovementStatus.HodApproval => m.HodUserId is not null && m.HodUserId == me.UserId,
        MovementStatus.HrApproval => MayApproveHr,
        MovementStatus.MdApproval => MayApproveMd,
        _ => false
    };

    /// <summary>Why the current user may not decide the movement's current stage, or null.</summary>
    private async Task<string?> DecideProblemAsync(EmployeeMovement m, CancellationToken ct)
    {
        if (!MovementWorkflow.IsInApproval(m.Status)) return "The movement is not waiting for a decision.";
        if (!IsStageApprover(m)) return m.Status == MovementStatus.HodApproval
            ? "Only the Head of the employee's department decides this stage."
            : $"Only the {(m.Status == MovementStatus.HrApproval ? "HR Manager" : "Managing Director")} decides this stage.";
        if (m.EmployeeUserId == me.UserId) return "You cannot decide a movement about yourself.";
        if (m.RaisedByUserId == me.UserId) return "You raised this movement, so someone else must approve it.";
        if (await steps.AnyAsync(s => s.EmployeeMovementId == m.Id && s.Action == MovementAction.Approved && s.ActorUserId == me.UserId, ct))
            return "You approved an earlier stage of this movement, so someone else must decide this one.";
        return null;
    }

    public async Task<Result> ApproveAsync(int id, string? comments, CancellationToken ct = default)
    {
        if (await movements.GetByIdAsync(id, ct) is not { } m || !(await VisibleAsync(ct))(m)) return Result.Failure("Movement not found.");
        if (await DecideProblemAsync(m, ct) is { } problem) return Result.Failure(problem);
        var now = DateTime.UtcNow;
        var next = MovementWorkflow.NextAfterApproval(m.Status);
        m.RecordStep(MovementAction.Approved, next, me.UserId, scope.UserName, Clean(comments), now);

        if (next == MovementStatus.Approved && m.EffectiveDate <= Today)
        {
            var effected = await EffectAsync(m, Today, me.UserId, scope.UserName, ct);
            if (!effected.Succeeded) return effected;
        }
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return saved;

        if (next == MovementStatus.Approved) await AfterApprovalAsync(m, scope.UserName, now, ct);
        else await TellApproverAsync(m, ct);
        return saved;
    }

    public async Task<Result> RejectAsync(int id, string? reason, CancellationToken ct = default)
    {
        if (await movements.GetByIdAsync(id, ct) is not { } m || !(await VisibleAsync(ct))(m)) return Result.Failure("Movement not found.");
        if (await DecideProblemAsync(m, ct) is { } problem) return Result.Failure(problem);
        reason = Clean(reason);
        if (reason is null || reason.Length < 5) return Result.Failure("Say why the movement is rejected.");
        m.RecordStep(MovementAction.Rejected, MovementStatus.Rejected, me.UserId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded)
            foreach (var uid in new[] { m.RaisedByUserId, m.HodUserId }.OfType<string>().Distinct())
                await mailer.ToUserAsync(uid, $"Movement {m.Number} rejected",
                    $"The {EnumText.Label(m.Type).ToLowerInvariant()} of <b>{E(m.EmployeeName)}</b> was rejected by {E(scope.UserName)}: {E(reason)}",
                    links.Movement(m.Id), "Open the movement", ct);
        return saved;
    }

    public async Task<Result> CancelAsync(int id, string? reason, CancellationToken ct = default)
    {
        if (await movements.GetByIdAsync(id, ct) is not { } m || !(await VisibleAsync(ct))(m)) return Result.Failure("Movement not found.");
        if (m.EmployeeUserId == me.UserId) return Result.Failure("Movement not found.");
        if (m.RaisedByUserId != me.UserId && !MayApproveHr) return Result.Failure("Only whoever raised the movement, or an HR Manager, can cancel it.");
        if (!MovementWorkflow.CanCancel(m.Status)) return Result.Failure("The movement can no longer be cancelled.");
        reason = Clean(reason);
        if (reason is null || reason.Length < 5) return Result.Failure("Say why the movement is cancelled.");
        var wasApproved = m.Status == MovementStatus.Approved;
        m.RecordStep(MovementAction.Cancelled, MovementStatus.Cancelled, me.UserId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded)
        {
            foreach (var uid in new[] { m.RaisedByUserId, m.HodUserId }.OfType<string>().Distinct())
                await mailer.ToUserAsync(uid, $"Movement {m.Number} cancelled",
                    $"The {EnumText.Label(m.Type).ToLowerInvariant()} of <b>{E(m.EmployeeName)}</b> was cancelled by {E(scope.UserName)}: {E(reason)}",
                    links.Movement(m.Id), "Open the movement", ct);
            if (wasApproved) // the employee had been told
                await mailer.ToUserAsync(m.EmployeeUserId, $"Your {EnumText.Label(m.Type).ToLowerInvariant()} ({m.Number}) has been cancelled",
                    "HR has cancelled this movement before it took effect. Please speak to HR or your Head of Department.", links.Home(), "Open GRSMS", ct);
        }
        return saved;
    }

    /// <summary>The next approver is asked to decide (the HOD, the HR Managers or the Managing Director).</summary>
    private async Task TellApproverAsync(EmployeeMovement m, CancellationToken ct)
    {
        var subject = $"Movement {m.Number} needs your approval";
        var html = $"{E(EnumText.Label(m.Type))} of <b>{E(m.EmployeeName)}</b> ({E(m.EmployeeNumber)}, {E(m.FromPositionTitle)}), " +
                   $"with effect from {m.EffectiveDate.ToString("d MMMM yyyy", Gb)}: {E(m.Reason)}";
        switch (m.Status)
        {
            case MovementStatus.HodApproval:
                await mailer.ToUserAsync(m.HodUserId, subject, html, links.Movement(m.Id), "Open the movement", ct);
                break;
            case MovementStatus.HrApproval:
                await mailer.ToRoleAsync(Roles.HrManager, [m.EmployeeUserId, m.RaisedByUserId], subject, html, links.Movement(m.Id), "Open the movement", ct);
                break;
            case MovementStatus.MdApproval:
                await mailer.ToRoleAsync(Roles.ManagingDirector, [m.EmployeeUserId], subject, html, links.Movement(m.Id), "Open the movement", ct);
                break;
        }
    }

    /// <summary>Fully approved: the letter is filed and the employee, whoever raised it, the HOD and HR are told.</summary>
    private async Task AfterApprovalAsync(EmployeeMovement m, string approver, DateTime now, CancellationToken ct)
    {
        var filed = await personnelFiles.FileLetterAsync(m.EmployeeUserId, PersonnelFileCategories.GeneratedLetters, LetterTitle(m),
            await LetterHtmlAsync(m, approver, now, ct), LetterSource, m.Id, now, ct);
        if (filed.Succeeded)
        {
            m.PersonnelFileDocumentId = filed.Value;
            await SaveAsync(ct);
        }
        var label = EnumText.Label(m.Type).ToLowerInvariant();
        var when = m.EffectiveDate.ToString("d MMMM yyyy", Gb);
        await mailer.ToUserAsync(m.EmployeeUserId, $"Your {label} has been approved",
            $"Your {label} ({E(m.Number)}) has been approved, with effect from <b>{when}</b>. Your letter is ready to read and print.",
            links.Movement(m.Id), "Read the letter", ct);
        var html = $"The {label} of <b>{E(m.EmployeeName)}</b> has been approved by the Managing Director, with effect from {when}" +
                   (m.Status == MovementStatus.Effected ? " (already in the job history)." : ". The job details change on that day.");
        foreach (var uid in new[] { m.RaisedByUserId, m.HodUserId }.OfType<string>().Distinct())
            await mailer.ToUserAsync(uid, $"Movement {m.Number} approved", html, links.Movement(m.Id), "Open the movement", ct);
        await mailer.ToRoleAsync(Roles.HrManager, [m.EmployeeUserId, m.RaisedByUserId, m.HodUserId], $"Movement {m.Number} approved", html,
            links.Movement(m.Id), "Open the movement", ct);
    }

    // ===================================================================== Putting into effect (approval or the daily job)

    /// <summary>
    /// The daily job: puts approved movements into effect on their date, ends acting appointments the day after their end date,
    /// and reminds HR and the Head of Department <see cref="MovementWorkflow.ActingEndReminderDays"/> days before one ends.
    /// Each movement is saved on its own, so one problem never stops the others.
    /// </summary>
    public async Task<MovementRunResult> RunDailyAsync(DateOnly today, CancellationToken ct = default, bool remind = true)
    {
        int effected = 0, ended = 0, reminded = 0;
        // Trust pass (1 Dec 2026, docs/46): each movement is loaded again inside the loop. A save conflict clears the database
        // context, so a movement loaded before it would be detached: its new status would be lost while the employee's job change
        // was saved, and the next run would add the same job history line again.
        foreach (var id in (await movements.ListAsync(m => m.Status == MovementStatus.Approved && m.EffectiveDate <= today, ct)).Select(m => m.Id).ToList())
        {
            if (await movements.GetByIdAsync(id, ct) is not { Status: MovementStatus.Approved } m) continue;
            var r = await EffectAsync(m, today, null, "System", ct);
            var saved = r.Succeeded ? await SaveAsync(ct) : r;
            if (saved.Succeeded) effected++;
            else logger.LogWarning("Movement {Number} could not be put into effect: {Errors}", m.Number, string.Join(" ", saved.Errors));
        }

        var actingIds = (await movements.ListAsync(m => m.Status == MovementStatus.Effected && m.Type == MovementType.ActingAppointment && m.EndDate < today, ct))
            .Select(m => m.Id).ToList();
        foreach (var id in actingIds)
        {
            if (await movements.GetByIdAsync(id, ct) is not { Status: MovementStatus.Effected } m) continue;
            var r = await EndActingAsync(m, ct);
            if (r.Succeeded && (await SaveAsync(ct)).Succeeded)
            {
                ended++;
                await mailer.ToUserAsync(m.EmployeeUserId, "Your acting appointment has ended",
                    $"Your acting appointment as <b>{E(m.ToPositionTitle)}</b> ended on {m.EndDate!.Value.ToString("d MMMM yyyy", Gb)}. " +
                    $"Your job details are back to <b>{E(m.FromPositionTitle)}</b>.", links.Home(), "Open GRSMS", ct);
            }
            else logger.LogWarning("The acting appointment {Number} could not be ended: {Errors}", m.Number, string.Join(" ", r.Errors));
        }

        await MoveOnFromInactiveHodsAsync(ct);
        if (!remind) return new MovementRunResult(effected, ended, reminded);
        var acting = await movements.ListAsync(m => m.Status == MovementStatus.Effected && m.Type == MovementType.ActingAppointment && m.EndDate != null, ct);
        foreach (var m in acting.Where(m => m.EndDate >= today && m.EndDate <= today.AddDays(MovementWorkflow.ActingEndReminderDays)))
        {
            if (!await notifications.ClaimReminderAsync($"acting-end:{m.Id}:{m.EndDate:yyyyMMdd}", ct)) continue;
            var hod = (await departments.GetByIdAsync(m.ToDepartmentId, ct))?.HeadOfDepartmentUserId;
            var subject = $"Acting appointment ending: {m.EmployeeName}";
            var html = $"<b>{E(m.EmployeeName)}</b> acts as <b>{E(m.ToPositionTitle)}</b> until <b>{m.EndDate!.Value.ToString("dddd d MMMM yyyy", Gb)}</b> ({E(m.Number)}). " +
                       $"The next day GRSMS puts them back as {E(m.FromPositionTitle)}. To keep them in the role, raise a promotion or a new acting appointment.";
            await mailer.ToRoleAsync(Roles.HrManager, [m.EmployeeUserId, hod], subject, html, links.Movement(m.Id), "Open the movement", ct);
            if (hod != m.EmployeeUserId) await mailer.ToUserAsync(hod, subject, html, links.Movement(m.Id), "Open the movement", ct);
            reminded++;
        }
        return new MovementRunResult(effected, ended, reminded);
    }

    /// <summary>
    /// Trust pass (1 Dec 2026, docs/46): movements waiting for a Head of Department whose account is no longer active (switched off
    /// on the Users page, or left) move on to HR, each saved on its own. Returns how many.
    /// </summary>
    public async Task<int> MoveOnFromInactiveHodsAsync(CancellationToken ct = default)
    {
        var moved = 0;
        var waiting = await movements.ListAsync(m => m.Status == MovementStatus.HodApproval && m.HodUserId != null, ct);
        foreach (var hod in waiting.Select(m => m.HodUserId!).Distinct().ToList())
        {
            if (await users.IsActiveStaffAsync(hod, ct)) continue;
            foreach (var id in waiting.Where(m => m.HodUserId == hod).Select(m => m.Id).ToList())
            {
                if (await movements.GetByIdAsync(id, ct) is not { Status: MovementStatus.HodApproval } m) continue;
                m.RecordStep(MovementAction.Reassigned, MovementStatus.HrApproval, null, "GRSMS",
                    "The Head of Department's account is no longer active, so the movement moved on to HR.", DateTime.UtcNow);
                if (!(await SaveAsync(ct)).Succeeded) continue;
                await TellApproverAsync(m, ct);
                moved++;
            }
        }
        if (moved > 0) logger.LogInformation("Movements: {Moved} moved on to HR (Head of Department no longer active)", moved);
        return moved;
    }

    /// <summary>
    /// Puts an approved movement into effect (not saved): the changed parts of the job are written to the employee, the open job
    /// history line is closed and a new one added. Parts the movement does not change keep their current value, so an update
    /// HR made after the movement was raised is not undone.
    /// </summary>
    private async Task<Result> EffectAsync(EmployeeMovement m, DateOnly today, string? actorId, string actorName, CancellationToken ct)
    {
        if (await employees.GetByIdAsync(m.EmployeeId, ct) is not { } e) return Result.Failure("Employee not found.");
        var now = DateTime.UtcNow;
        if (e.Status == EmployeeStatus.Separated)
        {
            m.RecordStep(MovementAction.Cancelled, MovementStatus.Cancelled, actorId, actorName, "The employee has left GREL.", now);
            return Result.Success();
        }
        var may = MovementWorkflow.Changes(m.Type);
        var (position, dept, site, grade, boss, type, contractEnd) = (e.PositionTitle, e.DepartmentId, e.SiteId, e.GradeId, e.ReportsToUserId, e.EmploymentType, e.ContractEndDate);
        if (may.HasFlag(MovementFields.Position)) position = m.ToPositionTitle;
        if (may.HasFlag(MovementFields.Department)) dept = m.ToDepartmentId;
        if (may.HasFlag(MovementFields.Site)) site = m.ToSiteId;
        if (may.HasFlag(MovementFields.Grade)) grade = m.ToGradeId;
        if (may.HasFlag(MovementFields.LineManager)) boss = m.ToReportsToUserId == e.UserId ? null : m.ToReportsToUserId;
        if (may.HasFlag(MovementFields.EmploymentType)) type = m.ToEmploymentType;
        if (may.HasFlag(MovementFields.ContractEnd)) contractEnd = m.ToContractEndDate;

        var note = $"{EnumText.Label(m.Type)} {m.Number}: {m.Reason}";
        var r = await ApplyJobAsync(e, m.EffectiveDate, position, dept, site, grade, boss, type, contractEnd, m.Id, note, actorId, ct);
        if (!r.Succeeded) return r;
        m.RecordStep(MovementAction.Effected, MovementStatus.Effected, actorId, actorName,
            m.EffectiveDate < today ? $"From {m.EffectiveDate.ToString("d MMM yyyy", Gb)}" : null, now);
        return Result.Success();
    }

    /// <summary>Ends an acting appointment (not saved): the parts it changed go back, unless HR has changed them since.</summary>
    private async Task<Result> EndActingAsync(EmployeeMovement m, CancellationToken ct)
    {
        if (await employees.GetByIdAsync(m.EmployeeId, ct) is not { } e) return Result.Failure("Employee not found.");
        var now = DateTime.UtcNow;
        if (e.Status != EmployeeStatus.Separated)
        {
            var position = e.PositionTitle == m.ToPositionTitle ? m.FromPositionTitle : e.PositionTitle;
            var grade = e.GradeId == m.ToGradeId ? m.FromGradeId : e.GradeId;
            var boss = e.ReportsToUserId == m.ToReportsToUserId && m.FromReportsToUserId != e.UserId ? m.FromReportsToUserId : e.ReportsToUserId;
            if ((position, grade, boss) != (e.PositionTitle, e.GradeId, e.ReportsToUserId))
            {
                var r = await ApplyJobAsync(e, m.EndDate!.Value.AddDays(1), position, e.DepartmentId, e.SiteId, grade, boss, e.EmploymentType, e.ContractEndDate,
                    m.Id, $"Acting appointment {m.Number} ended: back to the substantive position.", null, ct);
                if (!r.Succeeded) return r;
            }
        }
        m.RecordStep(MovementAction.ActingEnded, MovementStatus.Ended, null, "System", $"Ended on {m.EndDate!.Value.ToString("d MMM yyyy", Gb)}", now);
        return Result.Success();
    }

    /// <summary>Closes the open job history line and adds the new one; moves the user account with a change of department or site.</summary>
    private async Task<Result> ApplyJobAsync(Employee e, DateOnly from, string position, int dept, int site, int? grade, string? boss, EmploymentType type,
        DateOnly? contractEnd, int movementId, string note, string? actorId, CancellationToken ct)
    {
        if (e.DepartmentId != dept || e.SiteId != site)
        {
            var moved = await accounts.UpdatePlacementAsync(e.UserId, dept, site, ct);
            if (!moved.Succeeded) return moved;
        }
        var open = (await assignments.ListAsync(a => a.EmployeeId == e.Id && a.EffectiveTo == null, ct)).OrderByDescending(a => a.EffectiveFrom).FirstOrDefault();
        if (open is not null)
        {
            if (from < open.EffectiveFrom) from = open.EffectiveFrom; // the job changed again after the movement was raised
            open.EffectiveTo = from > open.EffectiveFrom ? from.AddDays(-1) : open.EffectiveFrom;
        }
        await leaveDays.OnGradeChangedAsync(e.Id, e.GradeId, grade, from, actorId is null ? "GRSMS" : scope.UserName, ct); // docs/46 §3.3: pro rata
        (e.PositionTitle, e.DepartmentId, e.SiteId, e.GradeId, e.ReportsToUserId, e.EmploymentType, e.ContractEndDate) =
            (position, dept, site, grade, boss, type, contractEnd);
        e.Version = Guid.NewGuid();
        e.Assignments.Add(new EmployeeAssignment
        {
            EmployeeId = e.Id, EffectiveFrom = from, PositionTitle = position, DepartmentId = dept, SiteId = site, GradeId = grade, ReportsToUserId = boss,
            EmploymentType = type, ContractEndDate = contractEnd, Source = AssignmentSource.Movement, SourceId = movementId,
            Note = note.Length > 500 ? note[..497] + "..." : note, RecordedByUserId = actorId
        });
        return Result.Success();
    }

    // ===================================================================== What changes, in words

    private static MovementFields ChangedFields(EmployeeMovement m)
    {
        var f = MovementFields.None;
        if (!string.Equals(m.ToPositionTitle, m.FromPositionTitle, StringComparison.Ordinal)) f |= MovementFields.Position;
        if (m.ToDepartmentId != m.FromDepartmentId) f |= MovementFields.Department;
        if (m.ToSiteId != m.FromSiteId) f |= MovementFields.Site;
        if (m.ToGradeId != m.FromGradeId) f |= MovementFields.Grade;
        if (m.ToReportsToUserId != m.FromReportsToUserId) f |= MovementFields.LineManager;
        if (m.ToEmploymentType != m.FromEmploymentType) f |= MovementFields.EmploymentType;
        if (m.ToContractEndDate != m.FromContractEndDate) f |= MovementFields.ContractEnd;
        return f;
    }

    private static IReadOnlyList<MovementChangeDto> Changes(EmployeeMovement m, Dictionary<int, string> deptNames, Dictionary<int, string> siteNames,
        Dictionary<int, string> gradeNames, IReadOnlyDictionary<string, string> people)
    {
        var changed = ChangedFields(m);
        var list = new List<MovementChangeDto>();
        string Grade(int? g) => g is { } x ? gradeNames.GetValueOrDefault(x, "?") : "No grade";
        string Boss(string? u) => u is null ? "The Head of Department" : people.GetValueOrDefault(u, "?");
        string Date(DateOnly? d) => d?.ToString("d MMM yyyy", Gb) ?? "None";
        if (changed.HasFlag(MovementFields.Position)) list.Add(new("Position", m.FromPositionTitle, m.ToPositionTitle));
        if (changed.HasFlag(MovementFields.Department)) list.Add(new("Department", deptNames.GetValueOrDefault(m.FromDepartmentId, "?"), deptNames.GetValueOrDefault(m.ToDepartmentId, "?")));
        if (changed.HasFlag(MovementFields.Site)) list.Add(new("Site", siteNames.GetValueOrDefault(m.FromSiteId, "?"), siteNames.GetValueOrDefault(m.ToSiteId, "?")));
        if (changed.HasFlag(MovementFields.Grade)) list.Add(new("Grade", Grade(m.FromGradeId), Grade(m.ToGradeId)));
        if (changed.HasFlag(MovementFields.LineManager)) list.Add(new("Line manager", Boss(m.FromReportsToUserId), Boss(m.ToReportsToUserId)));
        if (changed.HasFlag(MovementFields.EmploymentType)) list.Add(new("Employment type", EnumText.Label(m.FromEmploymentType), EnumText.Label(m.ToEmploymentType)));
        if (changed.HasFlag(MovementFields.ContractEnd)) list.Add(new("Contract end date", Date(m.FromContractEndDate), Date(m.ToContractEndDate)));
        return list;
    }

    /// <summary>One line for lists, e.g. "Officer → Senior Officer, G4 → G5".</summary>
    private static string Summary(EmployeeMovement m, Dictionary<int, string> deptNames, Dictionary<int, string> siteNames, Dictionary<int, string> gradeNames)
    {
        var changed = ChangedFields(m);
        var parts = new List<string>();
        if (changed.HasFlag(MovementFields.Position)) parts.Add($"{m.FromPositionTitle} → {m.ToPositionTitle}");
        if (changed.HasFlag(MovementFields.Department)) parts.Add($"to {deptNames.GetValueOrDefault(m.ToDepartmentId, "?")}");
        if (changed.HasFlag(MovementFields.Site)) parts.Add($"at {siteNames.GetValueOrDefault(m.ToSiteId, "?")}");
        if (changed.HasFlag(MovementFields.Grade)) parts.Add(m.ToGradeId is { } g ? $"grade {gradeNames.GetValueOrDefault(g, "?")}" : "no grade");
        if (changed.HasFlag(MovementFields.ContractEnd)) parts.Add(m.ToContractEndDate is { } d ? $"contract to {d.ToString("d MMM yyyy", Gb)}" : "made permanent");
        if (parts.Count == 0 && changed.HasFlag(MovementFields.LineManager)) parts.Add("new line manager");
        return string.Join(", ", parts);
    }

    // ===================================================================== The letter (built from encoded values only)

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string LetterTitle(EmployeeMovement m) => m.Type switch
    {
        MovementType.Promotion => $"Letter of promotion {m.Number}",
        MovementType.Transfer => $"Letter of transfer {m.Number}",
        MovementType.ActingAppointment => $"Letter of acting appointment {m.Number}",
        MovementType.ContractRenewal => $"Contract renewal {m.Number}",
        _ => $"Change of position {m.Number}"
    };

    private async Task<string> LetterHtmlAsync(EmployeeMovement m, string approver, DateTime date, CancellationToken ct)
    {
        var (deptNames, siteNames, gradeNames) = await NamesAsync(ct);
        var people = await users.GetDisplayNamesAsync(new[] { m.ToReportsToUserId }.OfType<string>(), ct);
        var changed = ChangedFields(m);
        string D(DateOnly d) => d.ToString("d MMMM yyyy", Gb);
        var from = $"<strong>{D(m.EffectiveDate)}</strong>";
        var position = $"<strong>{E(m.ToPositionTitle)}</strong>";
        var grade = changed.HasFlag(MovementFields.Grade) && m.ToGradeId is { } g ? $", grade <strong>{E(gradeNames.GetValueOrDefault(g))}</strong>" : "";
        var where = $"the <strong>{E(deptNames.GetValueOrDefault(m.ToDepartmentId))}</strong> department at <strong>{E(siteNames.GetValueOrDefault(m.ToSiteId))}</strong>";

        var body = m.Type switch
        {
            MovementType.Promotion =>
                $"<p>We are pleased to inform you that you have been promoted to the position of {position}{grade}, with effect from {from}.</p>",
            MovementType.Transfer =>
                $"<p>This is to inform you that you are transferred to {where}" +
                (changed.HasFlag(MovementFields.Position) ? $", as {position}" : "") + $", with effect from {from}.</p>",
            MovementType.ActingAppointment =>
                $"<p>You have been appointed to act as {position}{grade} from {from} to <strong>{D(m.EndDate!.Value)}</strong>. " +
                $"At the end of the acting appointment you return to your substantive position of {E(m.FromPositionTitle)}.</p>",
            MovementType.ContractRenewal => m.ToEmploymentType == EmploymentType.Permanent && m.FromEmploymentType != EmploymentType.Permanent
                ? $"<p>We are pleased to inform you that your appointment as {position} has been made permanent, with effect from {from}.</p>"
                : $"<p>We are pleased to inform you that your contract as {position} has been renewed, with effect from {from}, " +
                  $"to <strong>{(m.ToContractEndDate is { } end ? D(end) : "")}</strong>.</p>",
            _ =>
                $"<p>This is to inform you that your position changes to {position}{grade}, with effect from {from}.</p>"
        };
        var reportsTo = changed.HasFlag(MovementFields.LineManager)
            ? m.ToReportsToUserId is { } boss ? $"<p>You will report to {E(people.GetValueOrDefault(boss))}.</p>" : "<p>You will report to your Head of Department.</p>"
            : "";
        return $"<h3>{E(LetterTitle(m).Replace($" {m.Number}", ""))}</h3>" +
               $"<p><strong>Reference:</strong> {E(m.Number)}<br><strong>Date:</strong> {date.ToString("d MMMM yyyy", Gb)}</p>" +
               $"<p>Dear {E(m.EmployeeName)},</p>" +
               body + reportsTo +
               (m.LetterNote is null ? "" : $"<p>{E(m.LetterNote)}</p>") +
               "<p>All other terms and conditions of your employment remain unchanged.</p>" +
               $"<p>Yours faithfully,<br>{E(approver)}<br>Managing Director</p>" +
               $"<p class=\"small\">Staff number {E(m.EmployeeNumber)}</p>";
    }

    // ===================================================================== Helpers

    private static string Collapse(string? s) => string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private async Task<(Dictionary<int, string> Departments, Dictionary<int, string> Sites, Dictionary<int, string> Grades)> NamesAsync(CancellationToken ct) =>
        ((await departments.ListAsync(ct: ct)).ToDictionary(d => d.Id, d => d.Name),
         (await sites.ListAsync(ct: ct)).ToDictionary(s => s.Id, s => s.Name),
         (await grades.ListAsync(ct: ct)).ToDictionary(g => g.Id, GradeService.Label));

    private Task<Result> SaveAsync(CancellationToken ct) => unitOfWork.TrySaveAsync(ConflictMessage, ct);
}
