using Grsms.Application.Employees;
using Grsms.Domain.Employees;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;
using Grsms.Infrastructure.Identity;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 33 (1 December 2026, docs/44): separations. Who may record one (and every employee their own resignation), the
/// approval route with its skips, the exit checklist, completing on the day after the last working day (status Separated,
/// job history closed, open movements cancelled, account switched off), withdrawing, and the Super Admin's switch.
/// </summary>
public class SeparationServiceTests : OnboardingTestBase
{
    private string _md = "", _ama = "";
    private int _amaId;

    private async Task<T> RunSep<T>(Func<SeparationService, Task<T>> call)
    {
        using var scope = _db.NewScope();
        return await call(scope.ServiceProvider.GetRequiredService<SeparationService>());
    }

    private void AsHod() => As(_hod, Roles.HeadOfDepartment);
    private void AsMd() => As(_md, Roles.ManagingDirector);
    private void AsAma() => As(_ama, Roles.Employee);

    /// <summary>Ama: a Lab Technician in APM since two years ago; the MD.</summary>
    private async Task SetUpAsync()
    {
        _md = await _db.CreateUserAsync("md@grel.test", 1, Roles.ManagingDirector);
        _ama = await _db.CreateUserAsync("ama@grel.test", Apm, Roles.Employee);
        _amaId = await Db(async db =>
        {
            var since = Today.AddYears(-2);
            var e = new Employee
            {
                EmployeeNumber = "GREL-S1", UserId = _ama, PositionTitle = "Lab Technician", DepartmentId = Apm, SiteId = 2,
                EmploymentType = EmploymentType.Permanent, HireDate = since, Status = EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
            };
            e.Assignments.Add(new EmployeeAssignment
            {
                EffectiveFrom = since, PositionTitle = e.PositionTitle, DepartmentId = Apm, SiteId = 2, EmploymentType = e.EmploymentType,
                Source = AssignmentSource.Registration
            });
            db.Employees.Add(e);
            await db.SaveChangesAsync();
            return e.Id;
        });
    }

    private SeparationForm Resignation(DateOnly? last = null) => new()
    {
        EmployeeId = _amaId, Type = SeparationType.Resignation, ResignationReason = ResignationReason.FurtherStudies,
        NoticeDate = Today, LastWorkingDay = last ?? Today.AddDays(30), Reason = "Leaving to start a master's degree in September."
    };

    private async Task<int> RaiseAsync(SeparationForm form)
    {
        var r = await RunSep(s => s.RaiseAsync(form));
        Assert.True(r.Succeeded, string.Join(" ", r.Errors));
        return r.Value;
    }

    private async Task ApproveAsync(int id)
    {
        var r = await RunSep(s => s.ApproveAsync(id, null));
        Assert.True(r.Succeeded, string.Join(" ", r.Errors));
    }

    private Task<Separation> SeparationAsync(int id) => Db(db => db.Separations.Include(s => s.Checklist).SingleAsync(s => s.Id == id));
    private Task<Employee> AmaAsync() => Db(db => db.Employees.Include(e => e.Assignments).SingleAsync(e => e.Id == _amaId));

    private async Task<bool> AmaCanSignInAsync()
    {
        using var scope = _db.NewScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(_ama))!.IsActive;
    }

    [Fact]
    public async Task An_employee_resigns_it_goes_HOD_HR_MD_then_they_leave_the_day_after_their_last_day()
    {
        await SetUpAsync();
        AsAma();
        Assert.NotNull(await RunSep(s => s.MyEmployeeIdForResignationAsync()));
        Assert.False((await RunSep(s => s.RaiseAsync(new SeparationForm
        {
            EmployeeId = _amaId, Type = SeparationType.Dismissal, NoticeDate = Today, LastWorkingDay = Today, Reason = "Trying to dismiss myself."
        }))).Succeeded); // only one's own RESIGNATION
        var form = Resignation(Today.AddDays(-1));
        form.NoticeDate = Today.AddDays(-31); // notice a month ago, last day yesterday: leaves as soon as it is approved
        var id = await RaiseAsync(form);
        Assert.Equal((SeparationStatus.HodApproval, _hod), ((await SeparationAsync(id)).Status, (await SeparationAsync(id)).HodUserId));
        Assert.True((await RunSep(s => s.GetAsync(id)))!.CanWithdraw); // her own, while in approval

        AsHod();
        Assert.Equal(id, Assert.Single(await RunSep(s => s.MyWorkAsync())).Id);
        await ApproveAsync(id);
        AsHrManager();
        await ApproveAsync(id);
        AsMd();
        await ApproveAsync(id);

        var s = await SeparationAsync(id);
        Assert.Equal(SeparationStatus.Completed, s.Status);
        Assert.Equal(SeparationWorkflow.ChecklistItems.Count, s.Checklist.Count);
        var e = await AmaAsync();
        Assert.Equal((EmployeeStatus.Separated, Today.AddDays(-1)), (e.Status, e.LeftOn));
        Assert.Equal(Today.AddDays(-1), Assert.Single(e.Assignments).EffectiveTo); // the job history is closed, not deleted
        Assert.False(await AmaCanSignInAsync());

        // HR ticks the exit checklist; the letter accepts the resignation.
        AsHrManager();
        var item = s.Checklist.OrderBy(c => c.SortOrder).First();
        Assert.True((await RunSep(x => x.TickAsync(id, item.Id, true, "Handed over to the supervisor."))).Succeeded);
        var details = (await RunSep(x => x.GetAsync(id)))!;
        Assert.Equal(1, details.Checklist.Count(c => c.Done));
        var letter = (await RunSep(x => x.GetLetterAsync(id)))!;
        Assert.Contains("accept your resignation", letter.Html);
        Assert.DoesNotContain("GHS", letter.Html);
    }

    [Fact]
    public async Task Recorded_by_HR_it_goes_straight_to_the_MD_and_a_future_last_day_waits_for_the_daily_job()
    {
        await SetUpAsync();
        var hra = await _db.CreateUserAsync("hra@grel.test", 1, Roles.HrAdministrator);
        As(hra, Roles.HrAdministrator);
        Assert.True(await RunSep(s => s.CanRaiseForAsync(_amaId)));
        var id = await RaiseAsync(new SeparationForm
        {
            EmployeeId = _amaId, Type = SeparationType.Retirement, NoticeDate = Today, LastWorkingDay = Today.AddDays(10),
            Reason = "Reaches the compulsory retirement age of 60.", EligibleForRehire = true
        });
        Assert.Equal((SeparationStatus.MdApproval, null as string), ((await SeparationAsync(id)).Status, (await SeparationAsync(id)).HodUserId));

        // The Head is not asked but still sees it; HR cannot approve what they recorded.
        AsHod();
        Assert.Empty(await RunSep(s => s.MyWorkAsync()));
        Assert.NotNull(await RunSep(s => s.GetAsync(id)));
        AsMd();
        await ApproveAsync(id);
        Assert.Equal(SeparationStatus.Approved, (await SeparationAsync(id)).Status);
        Assert.Equal(EmployeeStatus.Active, (await AmaAsync()).Status); // still serving until the last day

        Assert.Equal(0, (await RunSep(s => s.RunDailyAsync(Today.AddDays(10)))).Completed); // the last day itself: still employed
        Assert.Equal(1, (await RunSep(s => s.RunDailyAsync(Today.AddDays(11)))).Completed);
        Assert.Equal(EmployeeStatus.Separated, (await AmaAsync()).Status);
        Assert.Equal(SeparationStatus.Completed, (await SeparationAsync(id)).Status);
    }

    [Fact]
    public async Task Who_may_record_what_and_one_open_separation_at_a_time()
    {
        await SetUpAsync();
        // A plain employee cannot record anyone else's separation.
        var other = await _db.CreateUserAsync("kofi@grel.test", Apm, Roles.Employee);
        As(other, Roles.Employee);
        Assert.False(await RunSep(s => s.CanRaiseForAsync(_amaId)));
        Assert.False((await RunSep(s => s.RaiseAsync(Resignation()))).Succeeded);

        // The Head records a dismissal: HR then the MD. Checks on the dates and details.
        AsHod();
        var bad = await RunSep(s => s.RaiseAsync(new SeparationForm { EmployeeId = _amaId, Type = SeparationType.Dismissal, NoticeDate = Today.AddDays(1), Reason = "short" }));
        Assert.False(bad.Succeeded);
        Assert.Contains(bad.Errors, e => e.Contains("future"));
        Assert.Contains(bad.Errors, e => e.Contains("last working day"));
        Assert.Contains(bad.Errors, e => e.Contains("details"));
        var id = await RaiseAsync(new SeparationForm
        {
            EmployeeId = _amaId, Type = SeparationType.Dismissal, NoticeDate = Today, LastWorkingDay = Today.AddDays(5),
            Reason = "Gross misconduct after the disciplinary hearing of 20 November."
        });
        Assert.Equal(SeparationStatus.HrApproval, (await SeparationAsync(id)).Status);

        // Only one open separation; the employee cannot see a dismissal before it is approved, nor withdraw it.
        Assert.False((await RunSep(s => s.RaiseAsync(Resignation()))).Succeeded);
        AsAma();
        Assert.Null(await RunSep(s => s.GetAsync(id)));
        Assert.False((await RunSep(s => s.CancelAsync(id, "I do not agree."))).Succeeded);

        // HR rejects: the employee is free again, and resigns instead.
        AsHrManager();
        Assert.False((await RunSep(s => s.RejectAsync(id, ""))).Succeeded);
        Assert.True((await RunSep(s => s.RejectAsync(id, "Refer back to the disciplinary committee."))).Succeeded);
        AsAma();
        var mine = await RaiseAsync(Resignation());
        Assert.True((await RunSep(s => s.CancelAsync(mine, "I have decided to stay."))).Succeeded); // withdrawn
        Assert.Equal(SeparationStatus.Cancelled, (await SeparationAsync(mine)).Status);
        Assert.Equal(EmployeeStatus.Active, (await AmaAsync()).Status);
    }

    [Fact]
    public async Task When_a_manager_leaves_what_waits_for_them_moves_to_HR_and_their_later_leave_is_cancelled()
    {
        await SetUpAsync();
        var kofi = await _db.CreateUserAsync("kofi@grel.test", Apm, Roles.Employee);
        var (waiting, ownLater, movement) = await Db(async db =>
        {
            var k = new Employee
            {
                EmployeeNumber = "GREL-S2", UserId = kofi, PositionTitle = "Assistant", DepartmentId = Apm, SiteId = 2, ReportsToUserId = _ama,
                EmploymentType = EmploymentType.Permanent, HireDate = Today.AddYears(-1), Status = EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
            };
            db.Employees.Add(k);
            await db.SaveChangesAsync();
            Grsms.Domain.Leave.LeaveRequest Leave(int employeeId, string userId, string number, DateOnly start, Grsms.Domain.Leave.LeaveStatus status, string? manager) => new()
            {
                Number = number, EmployeeId = employeeId, EmployeeUserId = userId, EmployeeName = number, EmployeeNumber = number, DepartmentId = Apm, LeaveTypeId = 1,
                StartDate = start, EndDate = start.AddDays(1), Days = 2, Status = status, ManagerUserId = manager, RaisedByUserId = userId, StatusChangedAt = DateTime.UtcNow
            };
            var w = Leave(k.Id, kofi, "LV-W", Today.AddDays(20), Grsms.Domain.Leave.LeaveStatus.ManagerApproval, _ama);
            var o = Leave(_amaId, _ama, "LV-O", Today.AddDays(40), Grsms.Domain.Leave.LeaveStatus.Approved, _hod);
            var m = new EmployeeMovement
            {
                Number = "MOV-W", EmployeeId = k.Id, EmployeeUserId = kofi, EmployeeName = "Kofi", EmployeeNumber = "GREL-S2", Type = MovementType.Promotion,
                DepartmentId = Apm, FromPositionTitle = "Assistant", ToPositionTitle = "Officer", FromDepartmentId = Apm, ToDepartmentId = Apm, FromSiteId = 2, ToSiteId = 2,
                EffectiveDate = Today.AddDays(30), Reason = "Promotion after review.", Status = MovementStatus.HodApproval, HodUserId = _ama, RaisedByUserId = _hod,
                StatusChangedAt = DateTime.UtcNow
            };
            db.AddRange(w, o, m);
            await db.SaveChangesAsync();
            return (w.Id, o.Id, m.Id);
        });

        AsHrManager();
        var id = await RaiseAsync(new SeparationForm
        {
            EmployeeId = _amaId, Type = SeparationType.Retirement, NoticeDate = Today.AddDays(-30), LastWorkingDay = Today.AddDays(-1), Reason = "Retires at 60 this month."
        });
        AsMd();
        await ApproveAsync(id);
        Assert.Equal(SeparationStatus.Completed, (await SeparationAsync(id)).Status);

        // docs/46 §3.2: the leave job's next run moves Kofi's waiting leave to his current approver, the Head of APM.
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Leave.LeaveService>().RunDailyAsync(Today, remind: false);
        var leaves = await Db(db => db.LeaveRequests.ToDictionaryAsync(l => l.Id, l => (l.Status, l.ManagerUserId)));
        Assert.Equal((Grsms.Domain.Leave.LeaveStatus.ManagerApproval, _hod), leaves[waiting]); // Kofi's leave no longer waits for Ama
        Assert.Equal(Grsms.Domain.Leave.LeaveStatus.Cancelled, leaves[ownLater].Status); // Ama's leave after her last day
        Assert.Equal(MovementStatus.HrApproval, (await Db(db => db.EmployeeMovements.SingleAsync(m => m.Id == movement))).Status);
    }

    [Fact]
    public async Task When_a_heads_account_is_switched_off_their_waiting_movements_and_separations_move_to_HR()
    {
        // Trust pass (1 Dec 2026, docs/46): no separation recorded; the account is simply switched off on the Users page.
        await SetUpAsync();
        var kofi = await _db.CreateUserAsync("kofi@grel.test", Apm, Roles.Employee);
        var (sepId, movId) = await Db(async db =>
        {
            var k = new Employee
            {
                EmployeeNumber = "GREL-S2", UserId = kofi, PositionTitle = "Assistant", DepartmentId = Apm, SiteId = 2,
                EmploymentType = EmploymentType.Permanent, HireDate = Today.AddYears(-1), Status = EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
            };
            db.Employees.Add(k);
            await db.SaveChangesAsync();
            var s = new Separation
            {
                Number = "SEP-W", EmployeeId = k.Id, EmployeeUserId = kofi, EmployeeName = "Kofi", EmployeeNumber = "GREL-S2", PositionTitle = "Assistant",
                DepartmentId = Apm, Type = SeparationType.Resignation, ResignationReason = ResignationReason.FurtherStudies, NoticeDate = Today,
                LastWorkingDay = Today.AddDays(30), Reason = "Leaving for further studies.", Status = SeparationStatus.HodApproval, HodUserId = _ama,
                RaisedByUserId = kofi, StatusChangedAt = DateTime.UtcNow
            };
            var m = new EmployeeMovement
            {
                Number = "MOV-W", EmployeeId = k.Id, EmployeeUserId = kofi, EmployeeName = "Kofi", EmployeeNumber = "GREL-S2", Type = MovementType.Promotion,
                DepartmentId = Apm, FromPositionTitle = "Assistant", ToPositionTitle = "Officer", FromDepartmentId = Apm, ToDepartmentId = Apm, FromSiteId = 2, ToSiteId = 2,
                EffectiveDate = Today.AddDays(30), Reason = "Promotion after review.", Status = MovementStatus.HodApproval, HodUserId = _ama, RaisedByUserId = _hod,
                StatusChangedAt = DateTime.UtcNow
            };
            db.AddRange(s, m);
            await db.SaveChangesAsync();
            return (s.Id, m.Id);
        });
        await RunSep(s => s.RunDailyAsync(Today)); // Ama is still active: nothing moves
        Assert.Equal(SeparationStatus.HodApproval, (await SeparationAsync(sepId)).Status);

        using (var scope = _db.NewScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var ama = (await users.FindByIdAsync(_ama))!;
            ama.IsActive = false;
            await users.UpdateAsync(ama);
        }
        await RunSep(s => s.RunDailyAsync(Today));
        using (var scope = _db.NewScope()) await scope.ServiceProvider.GetRequiredService<MovementService>().RunDailyAsync(Today, remind: false);
        Assert.Equal(SeparationStatus.HrApproval, (await SeparationAsync(sepId)).Status);
        Assert.Equal(MovementStatus.HrApproval, (await Db(db => db.EmployeeMovements.SingleAsync(m => m.Id == movId))).Status);
        Assert.True(await Db(db => db.SeparationActions.AnyAsync(x => x.SeparationId == sepId && x.Action == SeparationAction.Reassigned)));

        // docs/46 T6: a switched-off account receives no more workflow emails.
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Common.WorkflowMailer>()
                .ToUserAsync(_ama, "Sent after the account was switched off", "<p>Test</p>", "/", "Open");
        Assert.DoesNotContain(_db.SentEmails(), m => m.Contains("Sent after the account was switched off"));
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: hrm@grel.test") && m.Contains("needs your approval")); // HR is asked instead
    }

    [Fact]
    public async Task When_a_head_leaves_HR_is_asked_to_name_a_new_head_and_the_department_list_shows_it()
    {
        // Trust pass (1 Dec 2026, docs/46 T5).
        await SetUpAsync();
        await Db(async db =>
        {
            db.Departments.Add(new Grsms.Domain.Organization.Department
            {
                Name = "Quality Lab", Code = "QLAB", DivisionId = (await db.Departments.FindAsync(Apm))!.DivisionId, HeadOfDepartmentUserId = _ama
            });
            return await db.SaveChangesAsync();
        });
        AsHrManager();
        var id = await RaiseAsync(new SeparationForm
        {
            EmployeeId = _amaId, Type = SeparationType.Retirement, NoticeDate = Today.AddDays(-30), LastWorkingDay = Today.AddDays(-1), Reason = "Retires at 60 this month."
        });
        AsMd();
        await ApproveAsync(id);
        Assert.Equal(SeparationStatus.Completed, (await SeparationAsync(id)).Status);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: hrm@grel.test") && m.Contains("Subject: Name a new Head of Department"));

        using var scope = _db.NewScope();
        var list = await scope.ServiceProvider.GetRequiredService<Grsms.Application.Organization.IDepartmentService>().GetAllAsync();
        Assert.True(list.Single(d => d.Code == "QLAB").HeadIsInactive);
        Assert.False(list.Single(d => d.Id == Apm).HeadIsInactive);
    }

    [Fact]
    public async Task Head_rights_come_only_from_being_named_head_of_the_department()
    {
        // docs/46 §3.4 (GREL's decision): a former Head, still with the role and with APM as home department, has no Head rights there.
        var former = await _db.CreateUserAsync("former.hod@grel.test", Apm, Roles.HeadOfDepartment);
        As(former, Roles.HeadOfDepartment);
        using (var scope = _db.NewScope())
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<Grsms.Application.Common.AccessScope>().HodDepartmentIdsAsync());
        AsHod();
        using (var scope = _db.NewScope())
            Assert.Contains(Apm, await scope.ServiceProvider.GetRequiredService<Grsms.Application.Common.AccessScope>().HodDepartmentIdsAsync());
    }

    [Fact]
    public async Task A_head_of_department_cannot_see_their_own_dismissal_until_it_is_approved()
    {
        await SetUpAsync();
        var hodEmployee = await Db(async db =>
        {
            var e = new Employee
            {
                EmployeeNumber = "GREL-H1", UserId = _hod, PositionTitle = "Head of APM", DepartmentId = Apm, SiteId = 2, EmploymentType = EmploymentType.Permanent,
                HireDate = Today.AddYears(-5), Status = EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
            };
            db.Employees.Add(e);
            await db.SaveChangesAsync();
            return e.Id;
        });
        AsHrManager();
        var id = await RaiseAsync(new SeparationForm
        {
            EmployeeId = hodEmployee, Type = SeparationType.Dismissal, NoticeDate = Today, LastWorkingDay = Today.AddDays(30), Reason = "Decision of the disciplinary committee."
        });
        AsHod();
        Assert.Null(await RunSep(s => s.GetAsync(id))); // their own department, but their own case
        Assert.DoesNotContain(await RunSep(s => s.SearchAsync(new SeparationFilter { Tab = "all" })), r => r.Id == id);
        AsMd();
        await ApproveAsync(id);
        AsHod();
        Assert.True((await RunSep(s => s.GetAsync(id)))!.IsOwn); // once approved, with the letter
    }

    [Fact]
    public async Task Leaving_cancels_open_movements_and_nothing_shows_while_the_Super_Admin_has_Separations_off()
    {
        await SetUpAsync();
        var movementId = await Db(async db =>
        {
            var m = new EmployeeMovement
            {
                Number = "MOV-T-1", EmployeeId = _amaId, EmployeeUserId = _ama, EmployeeName = "Ama", EmployeeNumber = "GREL-S1", Type = MovementType.Transfer,
                DepartmentId = Apm, FromPositionTitle = "Lab Technician", ToPositionTitle = "Lab Technician", FromDepartmentId = Apm, ToDepartmentId = Apm,
                FromSiteId = 2, ToSiteId = 2, EffectiveDate = Today.AddDays(40), Reason = "Transfer to the factory lab.", Status = MovementStatus.HrApproval,
                RaisedByUserId = _hod, StatusChangedAt = DateTime.UtcNow
            };
            db.EmployeeMovements.Add(m);
            await db.SaveChangesAsync();
            return m.Id;
        });
        AsHrManager();
        var id = await RaiseAsync(new SeparationForm
        {
            EmployeeId = _amaId, Type = SeparationType.Death, NoticeDate = Today.AddDays(-2), Reason = "Passed away after a short illness."
        });
        AsMd();
        await ApproveAsync(id); // date of death has passed: completed at once
        Assert.Equal(SeparationStatus.Completed, (await SeparationAsync(id)).Status);
        Assert.Equal(MovementStatus.Cancelled, (await Db(db => db.EmployeeMovements.SingleAsync(m => m.Id == movementId))).Status);
        Assert.Null(await RunSep(s => s.GetLetterAsync(id))); // no letter for a death

        // Switched off (System settings → Modules in use): no menu, tasks, pages or raising.
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Settings.ISettingsStore>()
                .SaveAsync(new Dictionary<string, string?> { [Grsms.Domain.Settings.SettingCatalogue.SeparationsModule] = "false" });
        Assert.False(await RunSep(s => Task.FromResult(s.MayUse)));
        Assert.Null(await RunSep(s => s.GetAsync(id)));
        AsAma();
        Assert.Null(await RunSep(s => s.MyEmployeeIdForResignationAsync()));
    }
}
