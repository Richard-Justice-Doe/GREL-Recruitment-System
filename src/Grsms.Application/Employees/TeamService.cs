using Grsms.Application.Celebrations;
using Grsms.Application.Common;
using Grsms.Application.Common.Interfaces;
using Grsms.Application.Onboarding;
using Grsms.Application.Probation;
using Grsms.Application.Users;
using Grsms.Domain.Employees;
using Grsms.Domain.Onboarding;
using Grsms.Domain.Organization;
using Grsms.Domain.Probation;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;

namespace Grsms.Application.Employees;

/// <summary>One person on <i>My team</i>.</summary>
/// <param name="IsDirect">Reports to me: I am their line manager, or I head their department and they have no line manager.</param>
/// <param name="CanOpen">I may open their employee record (and so see their photo); otherwise the row is not a link.</param>
public sealed record TeamMemberDto(int EmployeeId, string Name, string EmployeeNumber, string PositionTitle, string Department, string Site,
    string? LineManager, DateOnly HireDate, EmploymentType EmploymentType, EmployeeStatus Status, DateOnly? ProbationEndDate,
    DateOnly? ContractEndDate, bool HasPhoto, bool ProfileIncomplete, bool IsDirect, bool CanOpen);

/// <summary>A new employee of my department whose onboarding is still before activation.</summary>
public sealed record NewStarterDto(int OnboardingId, string Number, string Name, string JobTitle, string Department, DateOnly StartDate, string Stage);

/// <param name="Scope"><see cref="TeamService.Direct"/> or <see cref="TeamService.Department"/>: which list <see cref="Members"/> is.</param>
/// <param name="HeadsDepartments">I head at least one department, so the department tab exists.</param>
public sealed record TeamDashboardDto(
    string Scope,
    bool HeadsDepartments,
    int DirectCount,
    int DepartmentCount,
    IReadOnlyList<TeamMemberDto> Members,
    IReadOnlyList<ProbationWorkItemDto> ProbationWork,
    IReadOnlyList<TeamMemberDto> ContractsEnding,
    IReadOnlyList<MyOnboardingTaskDto> InductionTasks,
    IReadOnlyList<NewStarterDto> NewStarters,
    IReadOnlyList<Celebrant> ComingUp)
{
    public int OnProbation => Members.Count(m => m.Status == EmployeeStatus.OnProbation);
    public int ProfilesIncomplete => Members.Count(m => m.ProfileIncomplete);
    public int Attention => ProbationWork.Count + ContractsEnding.Count + InductionTasks.Count;
}

/// <summary>
/// 30 November 2026 (docs/35 "Manager dashboard"; docs/42): <i>My team</i>, one page for anyone who manages people.
///
/// WHO IS ON MY TEAM (worked out from the records; there is no permission to grant):
///   * Direct reports: current employees whose line manager is me, or, with no line manager set, whose department I head
///     (the same rule as the organisation chart and the employee list's "Manager" column).
///   * Department (Heads of Department only): every current employee of the departments I head, as on the employee list.
/// Never myself, never separated staff. Someone with neither has no team: the page refuses and the menu hides the link.
///
/// Nothing here widens what anyone may see. A HOD already sees these people, their probation and new starters on other pages;
/// a line manager who is not a HOD sees only their direct reports' work details (no link to the record unless "Open employees"
/// allows it) and is already emailed when their contracts are about to end (ContractAlertService). No pay or other money figures.
/// </summary>
public class TeamService(
    IRepository<Employee> employees,
    IRepository<Department> departments,
    IRepository<Site> sites,
    IRepository<ProbationRecord> probations,
    IRepository<OnboardingRecord> onboardings,
    IUserDirectory users,
    ICurrentUserService me,
    AccessScope scope,
    ProbationService probation,
    OnboardingService onboarding,
    CelebrationService celebrations,
    EmployeePhotoService photos,
    ProfileCompletionService completion,
    Settings.ISettingsStore settings)
{
    /// <summary>1 Dec 2026: the Super Admin's switch (System settings → Modules in use). Off: no menu link, no page.</summary>
    public bool IsOn => settings.GetBool(Domain.Settings.SettingCatalogue.MyTeamModule);

    public const string Direct = "direct", Department = "department";
    /// <summary>Contracts ending within this many days are listed (the first contract alert goes out at 90 days).</summary>
    public const int ContractWindowDays = 90;
    /// <summary>Birthdays, work anniversaries and first days in the next this many days.</summary>
    public const int ComingUpDays = 14;

    private static readonly ProbationStatus[] OpenProbation =
        [ProbationStatus.InitialMeeting, ProbationStatus.InProgress, ProbationStatus.Extended, ProbationStatus.AwaitingHrDecision];

    /// <summary>For the menu: how many people I manage (direct reports plus my departments, counted once). Two small queries.</summary>
    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        if (me.UserId is not { } uid || !IsOn) return 0;
        var (headed, hodDepts) = await ScopeAsync(uid, ct);
        return (await TeamAsync(uid, headed, hodDepts, ct)).Count;
    }

    /// <summary>Everyone I manage, directly or as a HOD: current staff only, never myself.</summary>
    private Task<IReadOnlyList<Employee>> TeamAsync(string uid, List<int> headed, List<int> hodDepts, CancellationToken ct) =>
        employees.ListAsync(e => e.Status != EmployeeStatus.Separated && e.UserId != uid &&
            (e.ReportsToUserId == uid || (e.ReportsToUserId == null && headed.Contains(e.DepartmentId)) || hodDepts.Contains(e.DepartmentId)), ct);

    /// <summary>The page. Null when I manage nobody.</summary>
    public async Task<TeamDashboardDto?> GetAsync(string? requestedScope, DateOnly today, CancellationToken ct = default)
    {
        if (me.UserId is not { } uid || !IsOn) return null;
        var (headed, hodDepts) = await ScopeAsync(uid, ct);

        var everyone = (await TeamAsync(uid, headed, hodDepts, ct)).ToList();
        bool IsDirect(Employee e) => e.ReportsToUserId == uid || (e.ReportsToUserId == null && headed.Contains(e.DepartmentId));
        var direct = everyone.Where(IsDirect).ToList();
        var department = everyone.Where(e => hodDepts.Contains(e.DepartmentId)).ToList();
        if (direct.Count == 0 && department.Count == 0) return null;

        // The department list when I head one (it includes my direct reports there), unless I asked for my direct reports.
        var teamScope = department.Count > 0 && requestedScope != Direct ? Department : Direct;
        var shown = teamScope == Direct ? direct : department;

        var members = await MembersAsync(shown, IsDirect, today, ct);
        var all = teamScope == Direct ? members : await MembersAsync(everyone, IsDirect, today, ct);

        // Needs my attention: probation steps (HOD only; never HR decisions, those are on the Probation page), contracts ending
        // soon on the whole team, and induction tasks given to me.
        var probationWork = (await probation.MyWorkAsync(ct)).Where(w => !w.IsDecision).ToList();
        var contracts = all.Where(m => m.ContractEndDate is { } end && end >= today && end <= today.AddDays(ContractWindowDays))
            .OrderBy(m => m.ContractEndDate).ToList();
        var tasks = await onboarding.MyTasksAsync(ct);

        // Coming up: new starters of my departments, and the team's birthdays and work anniversaries (opt-outs already left out).
        var starters = new List<NewStarterDto>();
        if (hodDepts.Count > 0)
        {
            var before = OnboardingWorkflow.BeforeActivationStatuses.ToList();
            var deptNames = (await departments.ListAsync(d => hodDepts.Contains(d.Id), ct)).ToDictionary(d => d.Id, d => d.Name);
            starters = (await onboardings.ListAsync(o => hodDepts.Contains(o.DepartmentId) && before.Contains(o.Status) && o.EmployeeUserId != uid, ct))
                .OrderBy(o => o.StartDate)
                .Select(o => new NewStarterDto(o.Id, o.Number, o.EmployeeName, o.JobTitle, deptNames.GetValueOrDefault(o.DepartmentId, ""), o.StartDate,
                    EnumText.Label(o.Status)))
                .ToList();
        }
        var teamIds = everyone.Select(e => e.Id).ToHashSet();
        var comingUp = (await celebrations.BetweenAsync(today, today.AddDays(ComingUpDays), ct)).Where(c => teamIds.Contains(c.EmployeeId)).ToList();

        return new TeamDashboardDto(teamScope, hodDepts.Count > 0, direct.Count, department.Count, members, probationWork, contracts, tasks,
            starters, comingUp);
    }

    /// <summary>The departments I actually head (for direct reports) and those I see as a HOD (as the employee list does).</summary>
    private async Task<(List<int> Headed, List<int> HodDepartments)> ScopeAsync(string uid, CancellationToken ct)
    {
        var headed = (await departments.ListAsync(d => d.HeadOfDepartmentUserId == uid, ct)).Select(d => d.Id).ToList();
        var hod = (await scope.HodDepartmentIdsAsync(ct)).ToList();
        return (headed, hod);
    }

    private async Task<List<TeamMemberDto>> MembersAsync(List<Employee> people, Func<Employee, bool> isDirect, DateOnly today, CancellationToken ct)
    {
        if (people.Count == 0) return [];
        var visibility = await scope.VisibilityAsync(ct);
        var mayView = me.HasPermission(Permissions.ViewEmployees);
        bool CanOpen(Employee e) => mayView && AccessScope.CanSee(visibility, e.DepartmentId, e.UserId);

        var deptIds = people.Select(e => e.DepartmentId).Distinct().ToList();
        var depts = (await departments.ListAsync(d => deptIds.Contains(d.Id), ct)).ToDictionary(d => d.Id);
        var siteNames = (await sites.ListAsync(ct: ct)).ToDictionary(s => s.Id, s => s.Name);
        string? ManagerId(Employee e) => e.ReportsToUserId ?? (depts.GetValueOrDefault(e.DepartmentId)?.HeadOfDepartmentUserId is { } h && h != e.UserId ? h : null);
        var names = await users.GetDisplayNamesAsync(people.Select(e => e.UserId).Concat(people.Select(ManagerId).OfType<string>()).Distinct(), ct);

        var userIds = people.Select(e => e.UserId).ToList();
        var probationEnds = (await probations.ListAsync(p => userIds.Contains(p.EmployeeUserId) && OpenProbation.Contains(p.Status), ct))
            .GroupBy(p => p.EmployeeUserId).ToDictionary(g => g.Key, g => g.Max(p => p.EndDate));

        var withPhoto = await photos.WithPhotoAsync(people.Select(e => (e.Id, e.PhotoAttachmentId, e.OnboardingRecordId)).ToList(), ct);
        var completions = await completion.ForAsync(people.Select(e =>
            new CompletionInput(e.Id, e.UserId, e.OnboardingRecordId, e.GradeId, e.ReportsToUserId, e.DepartmentId, withPhoto.Contains(e.Id))).ToList(), ct);

        return people.Select(e => new TeamMemberDto(e.Id, names.GetValueOrDefault(e.UserId, e.EmployeeNumber), e.EmployeeNumber, e.PositionTitle,
                depts.GetValueOrDefault(e.DepartmentId)?.Name ?? "", siteNames.GetValueOrDefault(e.SiteId, ""),
                ManagerId(e) is { } m ? names.GetValueOrDefault(m) : null, e.HireDate, e.EmploymentType, e.Status,
                e.Status == EmployeeStatus.OnProbation && probationEnds.TryGetValue(e.UserId, out var probationEnd) ? probationEnd : null,
                e.ContractEndDate, withPhoto.Contains(e.Id) && CanOpen(e),
                completions.GetValueOrDefault(e.Id) is { } c && c.Percent < 100, isDirect(e), CanOpen(e)))
            .OrderBy(m => m.Department).ThenBy(m => m.Name)
            .ToList();
    }
}
