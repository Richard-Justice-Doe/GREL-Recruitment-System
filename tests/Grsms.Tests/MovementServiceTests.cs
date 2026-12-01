using Grsms.Application.Employees;
using Grsms.Domain.Employees;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;
using Grsms.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 31 (30 November 2026, docs/43): employee movements. Raising (who, for whom, what each type may change), the three
/// approval stages and their four-eyes rules, putting a movement into effect (job history line added, never edited), future
/// dates and acting appointments through the daily job, rejecting and cancelling, and who sees what.
/// </summary>
public class MovementServiceTests : OnboardingTestBase
{
    private string _md = "", _kwame = "";
    private int _kwameId, _g4, _g5;

    private async Task<T> RunMoves<T>(Func<MovementService, Task<T>> call)
    {
        using var scope = _db.NewScope();
        return await call(scope.ServiceProvider.GetRequiredService<MovementService>());
    }

    private void AsHod() => As(_hod, Roles.HeadOfDepartment);
    private void AsMd() => As(_md, Roles.ManagingDirector);

    /// <summary>Kwame: an APM Officer, grade G4, since a year ago; two grades; the MD.</summary>
    private async Task SetUpAsync()
    {
        _md = await _db.CreateUserAsync("md@grel.test", 1, Roles.ManagingDirector);
        _kwame = await _db.CreateUserAsync("kwame@grel.test", Apm, Roles.Employee);
        (_kwameId, _g4, _g5) = await Db(async db =>
        {
            var g4 = new Grade { Code = "G4", Name = "Officer", SortOrder = 4 };
            var g5 = new Grade { Code = "G5", Name = "Senior Officer", SortOrder = 5 };
            db.Grades.AddRange(g4, g5);
            await db.SaveChangesAsync();
            var since = Today.AddYears(-1);
            var e = new Employee
            {
                EmployeeNumber = "GREL-M1", UserId = _kwame, PositionTitle = "Process Officer", DepartmentId = Apm, SiteId = 2, GradeId = g4.Id,
                EmploymentType = EmploymentType.FixedTermContract, ContractEndDate = Today.AddMonths(2), HireDate = since, Status = EmployeeStatus.Active,
                StatusChangedAt = DateTime.UtcNow
            };
            e.Assignments.Add(new EmployeeAssignment
            {
                EffectiveFrom = since, PositionTitle = e.PositionTitle, DepartmentId = Apm, SiteId = 2, GradeId = g4.Id, EmploymentType = e.EmploymentType,
                ContractEndDate = e.ContractEndDate, Source = AssignmentSource.Registration
            });
            db.Employees.Add(e);
            await db.SaveChangesAsync();
            return (e.Id, g4.Id, g5.Id);
        });
    }

    private MovementForm Promotion(DateOnly? from = null) => new()
    {
        EmployeeId = _kwameId, Type = MovementType.Promotion, ToPositionTitle = "Senior Process Officer", ToGradeId = _g5, ToDepartmentId = Apm, ToSiteId = 2,
        EffectiveDate = from ?? Today, Reason = "Promoted after the 2026 performance review."
    };

    private async Task<int> RaiseAsync(MovementForm form)
    {
        var r = await RunMoves(s => s.RaiseAsync(form));
        Assert.True(r.Succeeded, string.Join(" ", r.Errors));
        return r.Value;
    }

    private async Task ApproveAsync(int id)
    {
        var r = await RunMoves(s => s.ApproveAsync(id, null));
        Assert.True(r.Succeeded, string.Join(" ", r.Errors));
    }

    private Task<EmployeeMovement> MovementAsync(int id) => Db(db => db.EmployeeMovements.SingleAsync(m => m.Id == id));
    private Task<Employee> KwameAsync() => Db(db => db.Employees.Include(e => e.Assignments).SingleAsync(e => e.Id == _kwameId));

    [Fact]
    public async Task A_promotion_raised_by_the_head_goes_to_HR_then_the_MD_and_changes_the_job_history_on_its_date()
    {
        await SetUpAsync();
        AsHod();
        var id = await RaiseAsync(Promotion());
        var m = await MovementAsync(id);
        Assert.Equal((MovementStatus.HrApproval, null as string), (m.Status, m.HodUserId)); // the Head raised it: stage 1 is skipped
        Assert.StartsWith($"MOV-{DateTime.UtcNow.Year}-", m.Number);

        // Before approval the employee cannot see it.
        As(_kwame, Roles.Employee);
        Assert.Null(await RunMoves(s => s.GetAsync(id)));

        // The Head cannot approve the HR stage; the HR Manager has it in their work.
        AsHod();
        Assert.False((await RunMoves(s => s.ApproveAsync(id, null))).Succeeded);
        AsHrManager();
        Assert.Equal(id, Assert.Single(await RunMoves(s => s.MyWorkAsync())).Id);
        await ApproveAsync(id);
        Assert.Equal(MovementStatus.MdApproval, (await MovementAsync(id)).Status);

        AsMd();
        await ApproveAsync(id);
        Assert.Equal(MovementStatus.Effected, (await MovementAsync(id)).Status); // effective today: at once

        var e = await KwameAsync();
        Assert.Equal(("Senior Process Officer", _g5), (e.PositionTitle, e.GradeId));
        Assert.Equal(EmploymentType.FixedTermContract, e.EmploymentType); // a promotion never touches the contract
        var lines = e.Assignments.OrderBy(a => a.Id).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(Today.AddDays(-1), lines[0].EffectiveTo); // the old line is closed, not edited
        Assert.Equal((AssignmentSource.Movement, id, null as DateOnly?), (lines[1].Source, lines[1].SourceId, lines[1].EffectiveTo));

        // Once approved, the employee sees it (without the approvers' comments) and reads the letter.
        As(_kwame, Roles.Employee);
        var mine = (await RunMoves(s => s.GetAsync(id)))!;
        Assert.True(mine.IsOwn);
        Assert.False(mine.CanCancel);
        var letter = (await RunMoves(s => s.GetLetterAsync(id)))!;
        Assert.Contains("promoted to the position of <strong>Senior Process Officer</strong>", letter.Html);
        Assert.DoesNotContain("GHS", letter.Html); // no money in GRSMS
    }

    [Fact]
    public async Task Who_may_raise_and_what_a_movement_must_change()
    {
        await SetUpAsync();
        // The Head of IT may not raise for APM staff; nobody raises for themself.
        As(_itHod, Roles.HeadOfDepartment);
        Assert.False((await RunMoves(s => s.RaiseAsync(Promotion()))).Succeeded);
        Assert.False(await RunMoves(s => s.CanRaiseForAsync(_kwameId)));
        As(_kwame, Roles.HrManager);
        Assert.Contains("yourself", Assert.Single((await RunMoves(s => s.RaiseAsync(Promotion()))).Errors));
        As(_staff, Roles.Employee);
        Assert.False((await RunMoves(s => s.RaiseAsync(Promotion()))).Succeeded);

        AsHod();
        // A promotion that changes neither position nor grade; a transfer to the same place; a renewal ending earlier.
        var nothing = Promotion();
        (nothing.ToPositionTitle, nothing.ToGradeId) = ("Process Officer", _g4);
        Assert.Contains("Change the position or the grade.", (await RunMoves(s => s.RaiseAsync(nothing))).Errors);
        var renewal = new MovementForm
        {
            EmployeeId = _kwameId, Type = MovementType.ContractRenewal, ToEmploymentType = EmploymentType.FixedTermContract,
            ToContractEndDate = Today.AddMonths(1), EffectiveDate = Today, Reason = "Renewed for the new season."
        };
        Assert.Contains((await RunMoves(s => s.RaiseAsync(renewal))).Errors, e => e.Contains("after the current one"));
        // An acting appointment needs an end date, at most 12 months on.
        var acting = new MovementForm
        {
            EmployeeId = _kwameId, Type = MovementType.ActingAppointment, ToPositionTitle = "Acting Plant Manager", EffectiveDate = Today,
            EndDate = Today.AddMonths(13), Reason = "Covers the Plant Manager's study leave."
        };
        Assert.Contains((await RunMoves(s => s.RaiseAsync(acting))).Errors, e => e.Contains("12 months"));

        // A promotion only takes the fields it may change: a department in the form is ignored.
        var p = Promotion();
        p.ToDepartmentId = It;
        var id = await RaiseAsync(p);
        Assert.Equal(Apm, (await MovementAsync(id)).ToDepartmentId);

        // One open movement at a time.
        Assert.Contains("still open", Assert.Single((await RunMoves(s => s.RaiseAsync(Promotion()))).Errors));
    }

    [Fact]
    public async Task Nobody_approves_what_they_raised_or_two_stages_of_the_same_movement()
    {
        await SetUpAsync();
        // 30 Nov 2026: raised by HR (an HR Manager): the Head's and HR's stages are skipped, straight to the MD.
        AsHrManager();
        var id = await RaiseAsync(Promotion());
        Assert.Equal((MovementStatus.MdApproval, null as string), ((await MovementAsync(id)).Status, (await MovementAsync(id)).HodUserId));
        Assert.False((await RunMoves(s => s.ApproveAsync(id, null))).Succeeded); // not the MD (and raised it)
        AsHod();
        Assert.Empty(await RunMoves(s => s.MyWorkAsync()));
        Assert.NotNull(await RunMoves(s => s.GetAsync(id))); // the Head still sees it (their department)

        AsMd();
        await ApproveAsync(id);
        Assert.Equal(MovementStatus.Effected, (await MovementAsync(id)).Status);

        // Raised by the Head: HR then the MD. Someone holding both HR and MD approvals decides only one of the two stages.
        var both = await _db.CreateUserAsync("hrmd@grel.test", 1, Roles.HrManager, Roles.ManagingDirector);
        AsHod();
        var renewal = await RaiseAsync(new MovementForm
        {
            EmployeeId = _kwameId, Type = MovementType.ContractRenewal, ToEmploymentType = EmploymentType.FixedTermContract,
            ToContractEndDate = Today.AddYears(1), EffectiveDate = Today, Reason = "Renewed for one more year."
        });
        Assert.Equal(MovementStatus.HrApproval, (await MovementAsync(renewal)).Status);
        As(both, Roles.HrManager, Roles.ManagingDirector);
        await ApproveAsync(renewal);
        Assert.Contains("earlier stage", Assert.Single((await RunMoves(s => s.ApproveAsync(renewal, null))).Errors));
        AsMd();
        await ApproveAsync(renewal);
        Assert.Equal(MovementStatus.Effected, (await MovementAsync(renewal)).Status);
    }

    [Fact]
    public async Task An_HR_Administrator_raises_straight_to_the_MD_and_nothing_shows_while_the_Super_Admin_has_Movements_off()
    {
        await SetUpAsync();
        var hra = await _db.CreateUserAsync("hra@grel.test", 1, Roles.HrAdministrator);
        As(hra, Roles.HrAdministrator);
        var id = await RaiseAsync(Promotion());
        Assert.Equal(MovementStatus.MdApproval, (await MovementAsync(id)).Status); // 1 Dec 2026: HR raised it

        // Switched off (System settings → Modules in use): no menu, no tasks, nothing to open, raise or decide.
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Settings.ISettingsStore>()
                .SaveAsync(new Dictionary<string, string?> { [Grsms.Domain.Settings.SettingCatalogue.MovementsModule] = "false" });
        AsMd();
        Assert.False(await RunMoves(s => Task.FromResult(s.MayUse)));
        Assert.Empty(await RunMoves(s => s.MyWorkAsync()));
        Assert.Null(await RunMoves(s => s.GetAsync(id)));
        Assert.False((await RunMoves(s => s.ApproveAsync(id, null))).Succeeded);
        As(hra, Roles.HrAdministrator);
        Assert.False(await RunMoves(s => s.CanRaiseForAsync(_kwameId)));
        Assert.Equal(MovementStatus.MdApproval, (await MovementAsync(id)).Status);
    }

    [Fact]
    public async Task An_HR_Manager_cannot_approve_a_movement_they_raised_even_with_MD_rights()
    {
        await SetUpAsync();
        var both = await _db.CreateUserAsync("hrmd@grel.test", 1, Roles.HrManager, Roles.ManagingDirector);
        As(both, Roles.HrManager, Roles.ManagingDirector);
        var id = await RaiseAsync(Promotion());
        Assert.Equal(MovementStatus.MdApproval, (await MovementAsync(id)).Status);
        Assert.Empty(await RunMoves(s => s.MyWorkAsync()));
        Assert.Contains("raised", Assert.Single((await RunMoves(s => s.ApproveAsync(id, null))).Errors));
        Assert.Contains("raised", (await RunMoves(s => s.GetAsync(id)))!.DecideBlockedReason);
    }

    [Fact]
    public async Task A_future_transfer_waits_for_its_date_and_the_daily_job_puts_it_into_effect()
    {
        await SetUpAsync();
        AsHod();
        var from = Today.AddDays(10);
        var id = await RaiseAsync(new MovementForm
        {
            EmployeeId = _kwameId, Type = MovementType.Transfer, ToDepartmentId = It, ToSiteId = 1, ToPositionTitle = "Process Officer",
            EffectiveDate = from, Reason = "Needed for the new IT plant systems project."
        });
        AsHrManager();
        await ApproveAsync(id);
        AsMd();
        await ApproveAsync(id);
        Assert.Equal(MovementStatus.Approved, (await MovementAsync(id)).Status);
        Assert.Equal(Apm, (await KwameAsync()).DepartmentId);

        // The receiving Head of Department sees it too.
        As(_itHod, Roles.HeadOfDepartment);
        Assert.NotNull(await RunMoves(s => s.GetAsync(id)));

        Assert.Equal(0, (await RunMoves(s => s.RunDailyAsync(from.AddDays(-1)))).Effected);
        Assert.Equal(1, (await RunMoves(s => s.RunDailyAsync(from))).Effected);
        var e = await KwameAsync();
        Assert.Equal((It, 1), (e.DepartmentId, e.SiteId));
        Assert.Equal(from, e.Assignments.Single(a => a.EffectiveTo == null).EffectiveFrom);
        Assert.Equal(It, await Db(db => db.Users.Where(u => u.Id == _kwame).Select(u => u.DepartmentId).SingleAsync())); // the account follows
        Assert.Equal(MovementStatus.Effected, (await MovementAsync(id)).Status);
        Assert.Equal(0, (await RunMoves(s => s.RunDailyAsync(from))).Effected); // once
    }

    [Fact]
    public async Task An_acting_appointment_is_reminded_once_then_undone_the_day_after_it_ends()
    {
        await SetUpAsync();
        AsHod();
        var end = Today.AddDays(10);
        var id = await RaiseAsync(new MovementForm
        {
            EmployeeId = _kwameId, Type = MovementType.ActingAppointment, ToPositionTitle = "Acting Plant Manager", ToGradeId = _g5,
            EffectiveDate = Today, EndDate = end, Reason = "Covers the Plant Manager's leave."
        });
        AsHrManager();
        await ApproveAsync(id);
        AsMd();
        await ApproveAsync(id);
        Assert.Equal("Acting Plant Manager", (await KwameAsync()).PositionTitle);

        // Still open: no new movement until it ends.
        AsHod();
        Assert.False((await RunMoves(s => s.RaiseAsync(Promotion()))).Succeeded);

        Assert.Equal(1, (await RunMoves(s => s.RunDailyAsync(Today))).Reminders);
        Assert.Equal(0, (await RunMoves(s => s.RunDailyAsync(Today))).Reminders);
        Assert.Equal(0, (await RunMoves(s => s.RunDailyAsync(end))).Ended);
        Assert.Equal(1, (await RunMoves(s => s.RunDailyAsync(end.AddDays(1)))).Ended);

        var e = await KwameAsync();
        Assert.Equal(("Process Officer", _g4), (e.PositionTitle, e.GradeId));
        Assert.Equal(end.AddDays(1), e.Assignments.Single(a => a.EffectiveTo == null).EffectiveFrom);
        Assert.Equal(MovementStatus.Ended, (await MovementAsync(id)).Status);
    }

    [Fact]
    public async Task Rejecting_or_cancelling_needs_a_reason_and_frees_the_employee_for_a_new_movement()
    {
        await SetUpAsync();
        AsHod();
        var id = await RaiseAsync(Promotion());
        AsHrManager();
        Assert.False((await RunMoves(s => s.RejectAsync(id, ""))).Succeeded);
        Assert.True((await RunMoves(s => s.RejectAsync(id, "No vacant senior post this year."))).Succeeded);
        Assert.Equal(MovementStatus.Rejected, (await MovementAsync(id)).Status);

        AsHod();
        var second = await RaiseAsync(Promotion(Today.AddDays(5)));
        As(_staff, Roles.Employee);
        Assert.False((await RunMoves(s => s.CancelAsync(second, "Not mine to cancel."))).Succeeded);
        AsHod();
        Assert.True((await RunMoves(s => s.CancelAsync(second, "Raised by mistake."))).Succeeded);
        Assert.Equal(MovementStatus.Cancelled, (await MovementAsync(second)).Status);

        // Lists: the HR Manager sees both; an unrelated member of staff sees none.
        AsHrManager();
        Assert.Equal(2, (await RunMoves(s => s.SearchAsync(new MovementFilter { Tab = "done" }))).Count);
        As(_staff, Roles.Employee);
        Assert.Empty(await RunMoves(s => s.SearchAsync(new MovementFilter { Tab = "all" })));
    }
}
