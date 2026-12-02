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
using Grsms.Domain.Security;
using Grsms.Domain.Settings;
using Microsoft.Extensions.Logging;
using static Grsms.Application.Common.Text;

namespace Grsms.Application.Employees;

/// <summary>
/// Phase 33 (1 December 2026, docs/44): separations: resignation, retirement, end of contract, dismissal, redundancy, death.
/// The rules of the workflow are in <see cref="SeparationWorkflow"/>.
///
/// WHO MAY DO WHAT (checked here, on the server):
///   * Raise   : "Record separations". With "See all departments" for anyone; a Head of Department for their own departments.
///               Never for oneself, EXCEPT that every employee may hand in their own resignation.
///   * Decide  : stage 1 the Head of the employee's department, stage 2 "Approve separations (HR Manager)", stage 3 "Approve
///               separations (Managing Director)". Nobody decides one about themselves, one they raised, or two stages.
///   * Withdraw: the employee, their own resignation, while it is in approval. Cancel: whoever raised it, or an HR Manager,
///               until it is completed.
///   * Checklist: HR (an HR Manager or HR Administrator) once it is approved.
///   * See     : "Open separations" with "See all departments": all; Heads of Department: their departments'; whoever raised
///               or decides it; the employee their own resignation at once, anything else once fully approved.
/// When the Managing Director approves, the exit checklist is created and the letter filed in the personnel file. The day after
/// the last working day (at once if it has passed) the employee becomes Separated: the job history line is closed, open movements
/// are cancelled and the account can no longer sign in. Switched on by the Super Admin (Modules in use).
/// </summary>
public class SeparationService(
    IRepository<Separation> separations,
    IRepository<SeparationActionLog> steps,
    IRepository<SeparationChecklistItem> checklist,
    IRepository<Employee> employees,
    IRepository<EmployeeAssignment> assignments,
    IRepository<EmployeeMovement> movements,
    IRepository<Grsms.Domain.Leave.LeaveRequest> leaveRequests,
    IRepository<Department> departments,
    IEmployeeAccounts accounts,
    IUserDirectory users,
    INumberGenerator numbers,
    IUnitOfWork unitOfWork,
    ICurrentUserService me,
    AccessScope scope,
    WorkflowMailer mailer,
    IAppLinks links,
    PersonnelFileService personnelFiles,
    Settings.ISettingsStore settings,
    ILogger<SeparationService> logger)
{
    private const string ConflictMessage = "Someone else updated this separation at the same moment. Please reload the page and try again.";
    private const string LetterSource = "SeparationLetter";
    private static readonly CultureInfo Gb = CultureInfo.GetCultureInfo("en-GB");
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>The last working day may be at most a year ahead.</summary>
    public const int MaxDaysAhead = 365;

    /// <summary>The Super Admin's switch (System settings → Modules in use). Off: no menu, tasks, raising or deciding.</summary>
    public bool IsOn => settings.GetBool(SettingCatalogue.SeparationsModule);

    private bool MayViewAll => me.HasPermission(Permissions.ViewSeparations) && me.HasPermission(Permissions.SeeAllDepartments);
    public bool MayRaise => IsOn && me.HasPermission(Permissions.RaiseSeparations);
    private bool MayApproveHr => me.HasPermission(Permissions.ApproveSeparationsHr);
    private bool MayApproveMd => me.HasPermission(Permissions.ApproveSeparationsMd);
    private bool IsHr => MayApproveHr || me.IsInRole(Roles.HrAdministrator) || me.IsInRole(Roles.HrManager);

    /// <summary>Whether the Separations page is of any use to the current user (for the menu).</summary>
    public bool MayUse => IsOn && (me.HasPermission(Permissions.ViewSeparations) || MayRaise || MayApproveHr || MayApproveMd);

    // ===================================================================== Raising

    /// <summary>My own employee record, if I may hand in my resignation (the Profile page's link); null otherwise.</summary>
    public async Task<int?> MyEmployeeIdForResignationAsync(CancellationToken ct = default)
    {
        if (!IsOn || me.UserId is not { } uid) return null;
        var e = (await employees.ListAsync(x => x.UserId == uid && x.Status != EmployeeStatus.Separated, ct)).FirstOrDefault();
        return e?.Id;
    }

    public async Task<SeparationRaiseContext?> RaiseContextAsync(int employeeId, CancellationToken ct = default)
    {
        if (await employees.GetByIdAsync(employeeId, ct) is not { } e || await RaiseProblemAsync(e, ct) is not null) return null;
        var name = (await users.GetDisplayNamesAsync([e.UserId], ct)).GetValueOrDefault(e.UserId, e.EmployeeNumber);
        var dept = (await departments.GetByIdAsync(e.DepartmentId, ct))?.Name ?? "";
        var open = await OpenSeparationAsync(e.Id, ct);
        return new SeparationRaiseContext(e.Id, name, e.EmployeeNumber, e.PositionTitle, dept, e.HireDate, EnumText.Label(e.EmploymentType), e.ContractEndDate,
            e.UserId == me.UserId, open?.Id, open?.Number);
    }

    public async Task<SeparationForm?> GetRaiseFormAsync(int employeeId, SeparationType? type, CancellationToken ct = default)
    {
        if (await employees.GetByIdAsync(employeeId, ct) is not { } e || await RaiseProblemAsync(e, ct) is not null) return null;
        var self = e.UserId == me.UserId;
        var t = self ? SeparationType.Resignation : type;
        return new SeparationForm
        {
            EmployeeId = e.Id, Type = t, NoticeDate = Today,
            LastWorkingDay = t == SeparationType.EndOfContract && e.ContractEndDate is { } end && end >= Today ? end : null
        };
    }

    /// <summary>Whether the current user may record a separation for this employee (the button on the employee page).</summary>
    public async Task<bool> CanRaiseForAsync(int employeeId, CancellationToken ct = default) =>
        MayRaise && await employees.GetByIdAsync(employeeId, ct) is { } e && e.UserId != me.UserId && await RaiseProblemAsync(e, ct) is null;

    private async Task<string?> RaiseProblemAsync(Employee e, CancellationToken ct)
    {
        if (!IsOn || me.UserId is null) return "Separations are not switched on.";
        if (e.Status == EmployeeStatus.Separated) return "This employee has already left GREL.";
        if (e.UserId == me.UserId) return null; // anyone may hand in their own resignation
        if (!MayRaise) return "You may not record separations.";
        if (!scope.SeesAllDepartments && !(await scope.HodDepartmentIdsAsync(ct)).Contains(e.DepartmentId))
            return "You may record separations only for the departments you head.";
        return null;
    }

    private async Task<Separation?> OpenSeparationAsync(int employeeId, CancellationToken ct) =>
        (await separations.ListAsync(s => s.EmployeeId == employeeId, ct)).FirstOrDefault(s => !SeparationWorkflow.IsFinal(s.Status));

    public async Task<Result<int>> RaiseAsync(SeparationForm form, CancellationToken ct = default)
    {
        if (await employees.GetByIdAsync(form.EmployeeId, ct) is not { } e) return Result.Failure<int>("Employee not found.");
        if (await RaiseProblemAsync(e, ct) is { } problem) return Result.Failure<int>(problem);
        if (await OpenSeparationAsync(e.Id, ct) is { } open)
            return Result.Failure<int>($"{open.Number} is still open for this employee. It must be completed, rejected or withdrawn first.");
        var self = e.UserId == me.UserId;
        if (form.Type is not { } type || !Enum.IsDefined(type)) return Result.Failure<int>("Choose the type of separation.");
        if (self && type != SeparationType.Resignation) return Result.Failure<int>("You can only hand in your own resignation.");

        var errors = new List<string>();
        if (type == SeparationType.Resignation && (form.ResignationReason is not { } why || !Enum.IsDefined(why)))
            errors.Add("Choose the main reason for leaving.");
        var notice = form.NoticeDate;
        var last = type == SeparationType.Death ? form.NoticeDate : form.LastWorkingDay;
        if (notice is not { } n) errors.Add(type == SeparationType.Death ? "Enter the date of death." : "Enter the date notice was given.");
        else
        {
            if (n > Today) errors.Add("The notice date cannot be in the future.");
            if (n < e.HireDate) errors.Add($"The notice date cannot be before the employee joined ({e.HireDate.ToString("d MMM yyyy", Gb)}).");
        }
        if (last is not { } l) errors.Add("Enter the last working day.");
        else if (notice is { } nd)
        {
            if (l < nd) errors.Add("The last working day cannot be before the notice date.");
            if (l > Today.AddDays(MaxDaysAhead)) errors.Add("The last working day can be at most a year from today.");
        }
        var reason = Clean(form.Reason);
        if (reason is null || reason.Length is < 10 or > 1000) errors.Add("Give the details (10 to 1000 characters).");
        var note = self ? null : Clean(form.LetterNote);
        if (note?.Length > 2000) errors.Add("Keep the extra paragraph for the letter to 2000 characters.");
        if (errors.Count > 0) return Result.Failure<int>([.. errors]);

        var now = DateTime.UtcNow;
        var hod = (await departments.GetByIdAsync(e.DepartmentId, ct))?.HeadOfDepartmentUserId;
        // Like movements: the stages up to and including the raiser's own are skipped. HR → straight to the MD. The employee's own
        // resignation goes through every stage (stage 1 skipped when the department has no Head or they are the Head).
        var byHr = !self && IsHr;
        var startsAtHod = !byHr && hod is not null && hod != e.UserId && hod != me.UserId;
        var s = new Separation
        {
            EmployeeId = e.Id, EmployeeUserId = e.UserId, EmployeeNumber = e.EmployeeNumber, PositionTitle = e.PositionTitle, DepartmentId = e.DepartmentId,
            Type = type, ResignationReason = type == SeparationType.Resignation ? form.ResignationReason : null,
            NoticeDate = notice!.Value, LastWorkingDay = last!.Value, Reason = reason!, LetterNote = note,
            EligibleForRehire = self ? null : form.EligibleForRehire, RaisedByUserId = me.UserId!, HodUserId = startsAtHod ? hod : null,
            Status = byHr ? SeparationStatus.MdApproval : startsAtHod ? SeparationStatus.HodApproval : SeparationStatus.HrApproval, StatusChangedAt = now
        };
        var number = await numbers.NextAsync($"SEP-{now.Year}", ct);
        s.Number = $"SEP-{now.Year}-{number:0000}";
        s.EmployeeName = (await users.GetDisplayNamesAsync([e.UserId], ct)).GetValueOrDefault(e.UserId, e.EmployeeNumber);
        s.RecordStep(SeparationAction.Raised, s.Status, me.UserId, scope.UserName, null, now);
        separations.Add(s);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return Result.Failure<int>([.. saved.Errors]);

        await TellApproverAsync(s, ct);
        if (byHr && hod is not null && hod != e.UserId && hod != me.UserId)
            await mailer.ToUserAsync(hod, $"Separation {s.Number} recorded by HR",
                $"HR recorded the {E(Label(s.Type))} of <b>{E(s.EmployeeName)}</b> ({E(s.EmployeeNumber)}), last working day " +
                $"{s.LastWorkingDay.ToString("d MMMM yyyy", Gb)}. It goes straight to the Managing Director; this is for your information.",
                links.Separation(s.Id), "Open the separation", ct);
        return Result.Success(s.Id);
    }

    // ===================================================================== Reading

    private async Task<Func<Separation, bool>> VisibleAsync(CancellationToken ct)
    {
        if (me.UserId is not { } uid || !IsOn) return _ => false;
        // One's own separation: only one's own resignation, or once fully approved, even for HR and Heads of Department.
        bool Own(Separation s) => s.RaisedByUserId == uid || IsApproved(s.Status);
        if (MayViewAll) return s => s.EmployeeUserId == uid ? Own(s) : true;
        var hodDepts = await scope.HodDepartmentIdsAsync(ct);
        var approveHr = MayApproveHr;
        var approveMd = MayApproveMd;
        return s => s.EmployeeUserId == uid ? Own(s)
                    : hodDepts.Contains(s.DepartmentId) || s.RaisedByUserId == uid || s.HodUserId == uid
                      || (approveHr && s.Status == SeparationStatus.HrApproval) || (approveMd && s.Status == SeparationStatus.MdApproval);
    }

    private static bool IsApproved(SeparationStatus s) => s is SeparationStatus.Approved or SeparationStatus.Completed;

    public async Task<IReadOnlyList<SeparationListItemDto>> SearchAsync(SeparationFilter filter, CancellationToken ct = default)
    {
        var visible = await VisibleAsync(ct);
        IEnumerable<Separation> q = (await separations.ListAsync(ct: ct)).Where(visible);
        if (filter.DepartmentId is { } dep) q = q.Where(s => s.DepartmentId == dep);
        if (filter.Type is { } type) q = q.Where(s => s.Type == type);
        var list = q.ToList();
        var waiting = new HashSet<int>();
        foreach (var s in list.Where(s => SeparationWorkflow.IsInApproval(s.Status)))
            if (await DecideProblemAsync(s, ct) is null) waiting.Add(s.Id);
        list = filter.Tab switch
        {
            "waiting" => list.Where(s => waiting.Contains(s.Id)).ToList(),
            "open" => list.Where(s => !SeparationWorkflow.IsFinal(s.Status)).ToList(),
            "done" => list.Where(s => SeparationWorkflow.IsFinal(s.Status)).ToList(),
            _ => list
        };
        return await RowsAsync(list.OrderByDescending(s => waiting.Contains(s.Id)).ThenByDescending(s => s.StatusChangedAt), waiting, ct);
    }

    /// <summary>The separations of one employee shown on their record (what the current user may see), newest first.</summary>
    public async Task<IReadOnlyList<SeparationListItemDto>> ForEmployeeAsync(int employeeId, CancellationToken ct = default)
    {
        var visible = await VisibleAsync(ct);
        var list = (await separations.ListAsync(s => s.EmployeeId == employeeId, ct)).Where(visible).ToList();
        return list.Count == 0 ? [] : await RowsAsync(list.OrderByDescending(s => s.Id), [], ct);
    }

    private async Task<IReadOnlyList<SeparationListItemDto>> RowsAsync(IEnumerable<Separation> list, HashSet<int> waiting, CancellationToken ct)
    {
        var rows = list.ToList();
        if (rows.Count == 0) return [];
        var ids = rows.Select(s => s.Id).ToList();
        var items = (await checklist.ListAsync(c => ids.Contains(c.SeparationId), ct)).GroupBy(c => c.SeparationId)
            .ToDictionary(g => g.Key, g => (Done: g.Count(c => c.DoneAt != null), Total: g.Count()));
        var deptNames = (await departments.ListAsync(ct: ct)).ToDictionary(d => d.Id, d => d.Name);
        return rows.Select(s =>
        {
            var (done, total) = items.GetValueOrDefault(s.Id);
            return new SeparationListItemDto(s.Id, s.Number, s.EmployeeName, s.EmployeeNumber, s.PositionTitle, deptNames.GetValueOrDefault(s.DepartmentId, ""),
                s.Type, s.LastWorkingDay, s.Status, waiting.Contains(s.Id), done, total);
        }).ToList();
    }

    /// <summary>The approvals waiting for me (for My tasks), oldest first.</summary>
    public async Task<IReadOnlyList<SeparationWorkItemDto>> MyWorkAsync(CancellationToken ct = default)
    {
        if (me.UserId is not { } uid || !IsOn) return [];
        var open = await separations.ListAsync(s => (s.Status == SeparationStatus.HodApproval && s.HodUserId == uid)
                                                    || (s.Status == SeparationStatus.HrApproval && MayApproveHr)
                                                    || (s.Status == SeparationStatus.MdApproval && MayApproveMd), ct);
        var work = new List<SeparationWorkItemDto>();
        foreach (var s in open)
            if (await DecideProblemAsync(s, ct) is null) work.Add(new(s.Id, s.Number, s.EmployeeName, s.Type, s.Status, s.StatusChangedAt));
        return work.OrderBy(w => w.Since).ToList();
    }

    public async Task<SeparationDetailsDto?> GetAsync(int id, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !(await VisibleAsync(ct))(s)) return null;
        var own = s.EmployeeUserId == me.UserId;
        var history = (await steps.ListAsync(x => x.SeparationId == s.Id, ct)).OrderBy(x => x.ActionAt).ThenBy(x => x.Id).ToList();
        var items = (await checklist.ListAsync(c => c.SeparationId == s.Id, ct)).OrderBy(c => c.SortOrder).ToList();
        var names = await users.GetDisplayNamesAsync(new[] { s.RaisedByUserId, s.HodUserId }.OfType<string>().Distinct(), ct);
        var decideProblem = SeparationWorkflow.IsInApproval(s.Status) ? await DecideProblemAsync(s, ct) : "";
        var wouldDecide = SeparationWorkflow.IsInApproval(s.Status) && IsStageApprover(s);
        var employee = await employees.GetByIdAsync(s.EmployeeId, ct);
        var canOpenEmployee = employee is not null && me.HasPermission(Permissions.ViewEmployees) &&
                              (scope.SeesAllDepartments || (await scope.HodDepartmentIdsAsync(ct)).Contains(employee.DepartmentId) || own);
        var firstStage = history.FirstOrDefault()?.ToStatus ?? s.Status; // where it started: the stages before it were skipped

        return new SeparationDetailsDto
        {
            Id = s.Id, Number = s.Number, EmployeeId = s.EmployeeId, EmployeeName = s.EmployeeName, EmployeeNumber = s.EmployeeNumber,
            PositionTitle = s.PositionTitle, DepartmentName = (await departments.GetByIdAsync(s.DepartmentId, ct))?.Name ?? "",
            Type = s.Type, ResignationReason = s.ResignationReason, Status = s.Status, NoticeDate = s.NoticeDate, LastWorkingDay = s.LastWorkingDay,
            Reason = s.Reason, LetterNote = s.LetterNote, EligibleForRehire = own ? null : s.EligibleForRehire,
            RaisedByName = names.GetValueOrDefault(s.RaisedByUserId, "?"), HodName = s.HodUserId is { } h ? names.GetValueOrDefault(h) : null,
            History = history.Select(x => new SeparationHistoryDto(x.Action, x.FromStatus, x.ToStatus, x.ActorName, own ? null : x.Comments, x.ActionAt)).ToList(),
            Checklist = items.Select(c => new SeparationChecklistDto(c.Id, c.Title, c.DoneAt is not null, c.DoneAt, c.DoneByName, c.Note)).ToList(),
            Stages = SeparationWorkflow.ApprovalStages.SkipWhile(x => x != firstStage && SeparationWorkflow.IsInApproval(firstStage)).ToList(),
            IsOwn = own, CanOpenEmployee = canOpenEmployee,
            CanDecide = decideProblem is null,
            DecideBlockedReason = wouldDecide ? decideProblem : null,
            CanCancel = !own && SeparationWorkflow.CanCancel(s.Status) && (s.RaisedByUserId == me.UserId || MayApproveHr),
            CanWithdraw = own && s.RaisedByUserId == me.UserId && SeparationWorkflow.IsInApproval(s.Status),
            CanTickChecklist = !own && IsHr && IsApproved(s.Status) && items.Count > 0,
            HasLetter = IsApproved(s.Status) && SeparationWorkflow.HasLetter(s.Type), LetterFiled = s.PersonnelFileDocumentId is not null
        };
    }

    /// <summary>The letter (approved separations, except a death): as filed in the personnel file, or built from the separation.</summary>
    public async Task<FiledLetterDto?> GetLetterAsync(int id, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !IsApproved(s.Status) || !SeparationWorkflow.HasLetter(s.Type) ||
            !(await VisibleAsync(ct))(s)) return null;
        if (s.PersonnelFileDocumentId is { } docId && await personnelFiles.GetLetterUncheckedAsync(docId, ct) is { } filed) return filed;
        var approval = (await steps.ListAsync(x => x.SeparationId == s.Id && x.ToStatus == SeparationStatus.Approved, ct)).FirstOrDefault();
        return new FiledLetterDto(0, "", s.EmployeeName, LetterTitle(s), LetterHtml(s, approval?.ActorName ?? "", approval?.ActionAt ?? s.StatusChangedAt),
            approval?.ActionAt ?? s.StatusChangedAt);
    }

    // ===================================================================== Deciding

    private bool IsStageApprover(Separation s) => s.Status switch
    {
        SeparationStatus.HodApproval => s.HodUserId is not null && s.HodUserId == me.UserId,
        SeparationStatus.HrApproval => MayApproveHr,
        SeparationStatus.MdApproval => MayApproveMd,
        _ => false
    };

    private async Task<string?> DecideProblemAsync(Separation s, CancellationToken ct)
    {
        if (!SeparationWorkflow.IsInApproval(s.Status)) return "The separation is not waiting for a decision.";
        if (!IsStageApprover(s)) return s.Status == SeparationStatus.HodApproval
            ? "Only the Head of the employee's department decides this stage."
            : $"Only the {(s.Status == SeparationStatus.HrApproval ? "HR Manager" : "Managing Director")} decides this stage.";
        if (s.EmployeeUserId == me.UserId) return "You cannot decide your own separation.";
        if (s.RaisedByUserId == me.UserId) return "You recorded this separation, so someone else must approve it.";
        if (await steps.AnyAsync(x => x.SeparationId == s.Id && x.Action == SeparationAction.Approved && x.ActorUserId == me.UserId, ct))
            return "You approved an earlier stage of this separation, so someone else must decide this one.";
        return null;
    }

    public async Task<Result> ApproveAsync(int id, string? comments, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !(await VisibleAsync(ct))(s)) return Result.Failure("Separation not found.");
        if (await DecideProblemAsync(s, ct) is { } problem) return Result.Failure(problem);
        var now = DateTime.UtcNow;
        var next = SeparationWorkflow.NextAfterApproval(s.Status);
        s.RecordStep(SeparationAction.Approved, next, me.UserId, scope.UserName, Clean(comments), now);
        if (next == SeparationStatus.Approved)
            for (var i = 0; i < SeparationWorkflow.ChecklistItems.Count; i++)
                s.Checklist.Add(new SeparationChecklistItem { SortOrder = i, Title = SeparationWorkflow.ChecklistItems[i] });
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return saved;

        if (next != SeparationStatus.Approved)
        {
            await TellApproverAsync(s, ct);
            return saved;
        }
        await AfterApprovalAsync(s, scope.UserName, now, ct);
        if (s.LastWorkingDay < Today) await CompleteAsync(s, me.UserId, scope.UserName, ct);
        return saved;
    }

    public async Task<Result> RejectAsync(int id, string? reason, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !(await VisibleAsync(ct))(s)) return Result.Failure("Separation not found.");
        if (await DecideProblemAsync(s, ct) is { } problem) return Result.Failure(problem);
        reason = Clean(reason);
        if (reason is null || reason.Length < 5) return Result.Failure("Say why the separation is rejected.");
        s.RecordStep(SeparationAction.Rejected, SeparationStatus.Rejected, me.UserId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded)
            foreach (var uid in new[] { s.RaisedByUserId, s.HodUserId }.OfType<string>().Distinct())
                await mailer.ToUserAsync(uid, $"Separation {s.Number} rejected",
                    $"The {E(Label(s.Type))} of <b>{E(s.EmployeeName)}</b> was rejected by {E(scope.UserName)}" +
                    (uid == s.EmployeeUserId ? ". Please speak to HR or your Head of Department." : $": {E(reason)}"),
                    links.Separation(s.Id), "Open the separation", ct);
        return saved;
    }

    /// <summary>Withdraw (the employee, their own resignation, while in approval) or cancel (whoever raised it, or an HR Manager).</summary>
    public async Task<Result> CancelAsync(int id, string? reason, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !(await VisibleAsync(ct))(s)) return Result.Failure("Separation not found.");
        var own = s.EmployeeUserId == me.UserId;
        if (own && !(s.RaisedByUserId == me.UserId && SeparationWorkflow.IsInApproval(s.Status)))
            return Result.Failure("Your resignation has been approved: to withdraw it, please speak to HR.");
        if (!own && s.RaisedByUserId != me.UserId && !MayApproveHr) return Result.Failure("Only whoever recorded the separation, or an HR Manager, can cancel it.");
        if (!SeparationWorkflow.CanCancel(s.Status)) return Result.Failure("The separation can no longer be cancelled.");
        reason = Clean(reason);
        if (reason is null || reason.Length < 5) return Result.Failure(own ? "Say why you are withdrawing your resignation." : "Say why the separation is cancelled.");
        var wasApproved = s.Status == SeparationStatus.Approved;
        s.RecordStep(SeparationAction.Cancelled, SeparationStatus.Cancelled, me.UserId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return saved;
        var what = own ? "withdrew their resignation" : $"cancelled the {E(Label(s.Type))}";
        foreach (var uid in new[] { s.RaisedByUserId, s.HodUserId }.OfType<string>().Distinct().Where(u => u != me.UserId))
            await mailer.ToUserAsync(uid, $"Separation {s.Number} {(own ? "withdrawn" : "cancelled")}",
                $"{E(scope.UserName)} {what} of <b>{E(s.EmployeeName)}</b>: {E(reason)}", links.Separation(s.Id), "Open the separation", ct);
        if (own || wasApproved)
            await mailer.ToRoleAsync(Roles.HrManager, [s.EmployeeUserId, me.UserId], $"Separation {s.Number} {(own ? "withdrawn" : "cancelled")}",
                $"{E(scope.UserName)} {what} of <b>{E(s.EmployeeName)}</b>: {E(reason)}", links.Separation(s.Id), "Open the separation", ct);
        if (wasApproved && !own)
            await mailer.ToUserAsync(s.EmployeeUserId, $"Your {Label(s.Type)} ({s.Number}) has been cancelled",
                "HR has cancelled this separation: you remain employed by GREL. Please speak to HR or your Head of Department.", links.Home(), "Open GRSMS", ct);
        return saved;
    }

    // ===================================================================== Exit checklist and rehire (HR)

    public async Task<Result> TickAsync(int id, int itemId, bool done, string? note, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !(await VisibleAsync(ct))(s)) return Result.Failure("Separation not found.");
        if (!IsHr || s.EmployeeUserId == me.UserId) return Result.Failure("Only HR ticks the exit checklist.");
        if (!IsApproved(s.Status)) return Result.Failure("The exit checklist starts once the separation is approved.");
        if (await checklist.GetByIdAsync(itemId, ct) is not { } item || item.SeparationId != s.Id) return Result.Failure("Checklist item not found.");
        note = Clean(note);
        if (note?.Length > 500) return Result.Failure("Keep the note to 500 characters.");
        item.DoneAt = done ? DateTime.UtcNow : null;
        item.DoneByName = done ? scope.UserName : null;
        item.Note = note;
        s.RecordStep(SeparationAction.ChecklistUpdated, s.Status, me.UserId, scope.UserName, $"{(done ? "Done" : "Not done")}: {item.Title}", DateTime.UtcNow);
        return await SaveAsync(ct);
    }

    public async Task<Result> SetRehireAsync(int id, bool? eligible, CancellationToken ct = default)
    {
        if (await separations.GetByIdAsync(id, ct) is not { } s || !(await VisibleAsync(ct))(s)) return Result.Failure("Separation not found.");
        if (!IsHr || s.EmployeeUserId == me.UserId) return Result.Failure("Only HR records whether GREL would employ them again.");
        s.EligibleForRehire = eligible;
        s.Version = Guid.NewGuid();
        return await SaveAsync(ct);
    }

    // ===================================================================== Messages

    private async Task TellApproverAsync(Separation s, CancellationToken ct)
    {
        var subject = $"Separation {s.Number} needs your approval";
        var html = $"{E(EnumText.Label(s.Type))} of <b>{E(s.EmployeeName)}</b> ({E(s.EmployeeNumber)}, {E(s.PositionTitle)}), " +
                   $"last working day {s.LastWorkingDay.ToString("d MMMM yyyy", Gb)}: {E(s.Reason)}";
        switch (s.Status)
        {
            case SeparationStatus.HodApproval:
                await mailer.ToUserAsync(s.HodUserId, subject, html, links.Separation(s.Id), "Open the separation", ct);
                break;
            case SeparationStatus.HrApproval:
                await mailer.ToRoleAsync(Roles.HrManager, [s.EmployeeUserId, s.RaisedByUserId], subject, html, links.Separation(s.Id), "Open the separation", ct);
                break;
            case SeparationStatus.MdApproval:
                await mailer.ToRoleAsync(Roles.ManagingDirector, [s.EmployeeUserId], subject, html, links.Separation(s.Id), "Open the separation", ct);
                break;
        }
    }

    /// <summary>Fully approved: the letter is filed (not for a death) and everyone concerned is told.</summary>
    private async Task AfterApprovalAsync(Separation s, string approver, DateTime now, CancellationToken ct)
    {
        if (SeparationWorkflow.HasLetter(s.Type))
        {
            var filed = await personnelFiles.FileLetterAsync(s.EmployeeUserId, PersonnelFileCategories.GeneratedLetters, LetterTitle(s),
                LetterHtml(s, approver, now), LetterSource, s.Id, now, ct);
            if (filed.Succeeded)
            {
                s.PersonnelFileDocumentId = filed.Value;
                await SaveAsync(ct);
            }
            await mailer.ToUserAsync(s.EmployeeUserId, $"Your {Label(s.Type)}: letter from GREL",
                $"Your {Label(s.Type)} ({E(s.Number)}) has been approved. Your last working day is <b>{s.LastWorkingDay.ToString("d MMMM yyyy", Gb)}</b>. " +
                "Your letter is ready to read and print. HR will contact you about the exit clearance.", links.Separation(s.Id), "Read the letter", ct);
        }
        var html = $"The {E(Label(s.Type))} of <b>{E(s.EmployeeName)}</b> ({E(s.PositionTitle)}) has been approved by the Managing Director. " +
                   $"Last working day: {s.LastWorkingDay.ToString("d MMMM yyyy", Gb)}. HR now works through the exit checklist.";
        foreach (var uid in new[] { s.RaisedByUserId, s.HodUserId }.OfType<string>().Distinct().Where(u => u != s.EmployeeUserId))
            await mailer.ToUserAsync(uid, $"Separation {s.Number} approved", html, links.Separation(s.Id), "Open the separation", ct);
        await mailer.ToRoleAsync(Roles.HrManager, [s.EmployeeUserId, s.RaisedByUserId, s.HodUserId], $"Separation {s.Number} approved", html,
            links.Separation(s.Id), "Open the separation", ct);
    }

    // ===================================================================== Completing (approval or the daily job)

    /// <summary>The daily job: completes approved separations whose last working day has passed. Each one is saved on its own.</summary>
    public async Task<SeparationRunResult> RunDailyAsync(DateOnly today, CancellationToken ct = default)
    {
        var done = 0;
        // Trust pass (1 Dec 2026, docs/46): loaded again inside the loop, as a save conflict clears the database context (see
        // MovementService.RunDailyAsync).
        foreach (var id in (await separations.ListAsync(s => s.Status == SeparationStatus.Approved && s.LastWorkingDay < today, ct)).Select(s => s.Id).ToList())
            if (await separations.GetByIdAsync(id, ct) is { Status: SeparationStatus.Approved } s && await CompleteAsync(s, null, "System", ct)) done++;
        await MoveOnFromInactiveHodsAsync(ct);
        return new SeparationRunResult(done);
    }

    /// <summary>
    /// Trust pass (1 Dec 2026, docs/46): separations waiting for a Head of Department whose account is no longer active (switched
    /// off on the Users page) move on to HR, each saved on its own. Returns how many.
    /// </summary>
    public async Task<int> MoveOnFromInactiveHodsAsync(CancellationToken ct = default)
    {
        var moved = 0;
        var waiting = await separations.ListAsync(s => s.Status == SeparationStatus.HodApproval && s.HodUserId != null, ct);
        foreach (var hod in waiting.Select(s => s.HodUserId!).Distinct().ToList())
        {
            if (await users.IsActiveStaffAsync(hod, ct)) continue;
            foreach (var id in waiting.Where(s => s.HodUserId == hod).Select(s => s.Id).ToList())
            {
                if (await separations.GetByIdAsync(id, ct) is not { Status: SeparationStatus.HodApproval } s) continue;
                s.RecordStep(SeparationAction.Reassigned, SeparationStatus.HrApproval, null, "GRSMS",
                    "The Head of Department's account is no longer active, so the separation moved on to HR.", DateTime.UtcNow);
                if (!(await SaveAsync(ct)).Succeeded) continue;
                await TellApproverAsync(s, ct);
                moved++;
            }
        }
        if (moved > 0) logger.LogInformation("Separations: {Moved} moved on to HR (Head of Department no longer active)", moved);
        return moved;
    }

    /// <summary>
    /// The employee leaves: status Separated (left on the last working day), the open job history line closes on that day, open
    /// movements and leave after the last day are cancelled, approvals waiting for them move on to HR, and the account can no
    /// longer sign in. Saved here; true when it worked.
    /// </summary>
    private async Task<bool> CompleteAsync(Separation s, string? actorId, string actorName, CancellationToken ct)
    {
        if (await employees.GetByIdAsync(s.EmployeeId, ct) is not { } e)
        {
            logger.LogWarning("Separation {Number}: employee {Id} not found", s.Number, s.EmployeeId);
            return false;
        }
        var now = DateTime.UtcNow;
        (e.Status, e.LeftOn, e.StatusChangedAt, e.Version) = (EmployeeStatus.Separated, s.LastWorkingDay, now, Guid.NewGuid());
        if ((await assignments.ListAsync(a => a.EmployeeId == e.Id && a.EffectiveTo == null, ct)).FirstOrDefault() is { } open)
            open.EffectiveTo = s.LastWorkingDay > open.EffectiveFrom ? s.LastWorkingDay : open.EffectiveFrom;
        foreach (var m in await movements.ListAsync(m => m.EmployeeId == e.Id, ct))
            if (MovementWorkflow.CanCancel(m.Status))
                m.RecordStep(MovementAction.Cancelled, MovementStatus.Cancelled, actorId, actorName, $"The employee left GREL ({s.Number}).", now);

        // Nothing may wait for someone who has left (1 Dec 2026): their own leave after the last day is cancelled, and what waits
        // for their approval as Head of Department moves on to HR. Leave waiting for them as line manager is moved by the leave job's
        // next run to the employee's current approver (the Head of Department, else HR: LeaveService.RefreshManagersAsync, docs/46 §3.2).
        var left = $"{s.EmployeeName} left GREL ({s.Number}).";
        foreach (var l in await leaveRequests.ListAsync(l => l.EmployeeId == e.Id && l.StartDate > s.LastWorkingDay, ct))
            if (Grsms.Domain.Leave.LeaveWorkflow.IsPending(l.Status) || l.Status == Grsms.Domain.Leave.LeaveStatus.Approved)
                l.RecordStep(Grsms.Domain.Leave.LeaveAction.Reassigned, Grsms.Domain.Leave.LeaveStatus.Cancelled, actorId, actorName, left, now);
        foreach (var m in await movements.ListAsync(m => m.HodUserId == e.UserId && m.Status == MovementStatus.HodApproval, ct))
            m.RecordStep(MovementAction.Reassigned, MovementStatus.HrApproval, actorId, actorName, left, now);
        foreach (var other in await separations.ListAsync(x => x.HodUserId == e.UserId && x.Status == SeparationStatus.HodApproval && x.Id != s.Id, ct))
            other.RecordStep(SeparationAction.Reassigned, SeparationStatus.HrApproval, actorId, actorName, left, now);
        s.RecordStep(SeparationAction.Completed, SeparationStatus.Completed, actorId, actorName,
            $"Last working day {s.LastWorkingDay.ToString("d MMM yyyy", Gb)}", now);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded)
        {
            logger.LogWarning("Separation {Number} could not be completed: {Errors}", s.Number, string.Join(" ", saved.Errors));
            return false;
        }
        var blocked = await accounts.BlockSignInAsync(e.UserId, ct);
        if (!blocked.Succeeded)
        {
            logger.LogWarning("Separation {Number}: the account was left active: {Errors}", s.Number, string.Join(" ", blocked.Errors));
            await mailer.ToRoleAsync(Roles.HrManager, [e.UserId], $"{s.EmployeeName} has left: switch off their account",
                $"{E(s.EmployeeName)} left GREL ({E(s.Number)}), but their GRSMS account could not be switched off automatically: " +
                $"{E(string.Join(" ", blocked.Errors))}", links.Separation(s.Id), "Open the separation", ct);
        }

        // Trust pass (1 Dec 2026, docs/46 T5): a Head of Department who leaves is still named on their departments, and the
        // recruitment, probation and hiring steps of those departments would wait for them. HR is asked to name a new Head.
        var headed = (await departments.ListAsync(d => d.HeadOfDepartmentUserId == e.UserId, ct)).Select(d => d.Name).OrderBy(n => n).ToList();
        if (headed.Count > 0)
            await mailer.ToRoleAsync(Roles.HrManager, [e.UserId], $"Name a new Head of Department: {s.EmployeeName} has left",
                $"{E(s.EmployeeName)} has left GREL ({E(s.Number)}) and was Head of <b>{E(string.Join(", ", headed))}</b>. Until a new Head is named " +
                "(Administration → Departments), the Head of Department steps of recruitment, interviews, hiring and probation in " +
                $"{(headed.Count == 1 ? "that department" : "those departments")} wait.", links.Separation(s.Id), "Open the separation", ct);
        return true;
    }

    // ===================================================================== The letter (built from encoded values only)

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string Label(SeparationType t) => EnumText.Label(t).ToLowerInvariant();

    private static string LetterTitle(Separation s) => s.Type switch
    {
        SeparationType.Resignation => $"Acceptance of resignation {s.Number}",
        SeparationType.Retirement => $"Notice of retirement {s.Number}",
        SeparationType.EndOfContract => $"Notice of end of contract {s.Number}",
        SeparationType.Dismissal => $"Termination of employment {s.Number}",
        SeparationType.Redundancy => $"Notice of redundancy {s.Number}",
        _ => $"Separation {s.Number}"
    };

    private static string LetterHtml(Separation s, string approver, DateTime date)
    {
        string D(DateOnly d) => d.ToString("d MMMM yyyy", Gb);
        var last = $"<strong>{D(s.LastWorkingDay)}</strong>";
        var position = $"<strong>{E(s.PositionTitle)}</strong>";
        var body = s.Type switch
        {
            SeparationType.Resignation =>
                $"<p>We acknowledge receipt of your notice of resignation dated {D(s.NoticeDate)} from the position of {position}, and accept your resignation. " +
                $"Your last working day will be {last}.</p>",
            SeparationType.Retirement =>
                $"<p>This is to confirm that you retire from the service of GREL as {position}. Your last working day will be {last}.</p>",
            SeparationType.EndOfContract =>
                $"<p>This is to inform you that your contract as {position} ends on {last} and will not be renewed.</p>",
            SeparationType.Dismissal =>
                $"<p>This is to inform you that your employment with GREL as {position} is terminated. Your last working day will be {last}.</p>",
            SeparationType.Redundancy =>
                $"<p>We regret to inform you that your position of {position} has become redundant. Your last working day will be {last}.</p>",
            _ => ""
        };
        var thanks = s.Type is SeparationType.Dismissal ? "" : "<p>We thank you for your service to GREL and wish you every success in the future.</p>";
        return $"<h3>{E(LetterTitle(s).Replace($" {s.Number}", ""))}</h3>" +
               $"<p><strong>Reference:</strong> {E(s.Number)}<br><strong>Date:</strong> {date.ToString("d MMMM yyyy", Gb)}</p>" +
               $"<p>Dear {E(s.EmployeeName)},</p>" +
               body +
               (s.LetterNote is null ? "" : $"<p>{E(s.LetterNote)}</p>") +
               "<p>Before your last working day, please hand over your work to your Head of Department, return all company property and " +
               "complete the exit clearance with Human Resources. Your final entitlements will be settled in line with GREL's conditions of service.</p>" +
               thanks +
               $"<p>Yours faithfully,<br>{E(approver)}<br>Managing Director</p>" +
               $"<p class=\"small\">Staff number {E(s.EmployeeNumber)}</p>";
    }

    private Task<Result> SaveAsync(CancellationToken ct) => unitOfWork.TrySaveAsync(ConflictMessage, ct);
}
