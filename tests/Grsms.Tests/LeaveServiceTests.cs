using Grsms.Application.Leave;
using Grsms.Domain.Employees;
using Grsms.Domain.Leave;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;
using Grsms.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 30 (1 December 2026, docs/45): leave. The route (line manager → HR), working days (weekends and public holidays left
/// out), balances by grade with carry-forward, the checks on a request, HR recording leave and recalling staff, cancelling,
/// and the Super Admin's switch. Dates are in March next year so weekends and holidays are known.
/// </summary>
public class LeaveServiceTests : OnboardingTestBase
{
    private const int Annual = 1, Sick = 3, Unpaid = 8;
    private string _boss = "", _esi = "";
    private int _esiId, _g5;
    private static int Year => Today.Year + 1;

    /// <summary>The first Monday of March next year.</summary>
    private static DateOnly Monday
    {
        get
        {
            var d = new DateOnly(Year, 3, 1);
            while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
            return d;
        }
    }

    private async Task<T> RunLeave<T>(Func<LeaveService, Task<T>> call)
    {
        using var scope = _db.NewScope();
        return await call(scope.ServiceProvider.GetRequiredService<LeaveService>());
    }

    private void AsBoss() => As(_boss, Roles.Employee);
    private void AsEsi() => As(_esi, Roles.Employee);

    /// <summary>Esi: grade G5 (20 annual days), reports to her boss; a public holiday on the Wednesday of the test week.</summary>
    private async Task SetUpAsync()
    {
        _boss = await _db.CreateUserAsync("boss@grel.test", Apm, Roles.Employee);
        _esi = await _db.CreateUserAsync("esi@grel.test", Apm, Roles.Employee);
        (_esiId, _g5) = await Db(async db =>
        {
            var g5 = new Grade { Code = "G5", Name = "Senior Officer", SortOrder = 5 };
            db.Grades.Add(g5);
            await db.SaveChangesAsync();
            db.LeaveGradeEntitlements.Add(new LeaveGradeEntitlement { LeaveTypeId = Annual, GradeId = g5.Id, Days = 20 });
            db.PublicHolidays.Add(new PublicHoliday { Date = Monday.AddDays(2), Name = "Test holiday" });
            foreach (var (uid, number, boss) in new[] { (_boss, "GREL-L0", (string?)null), (_esi, "GREL-L1", _boss) })
                db.Employees.Add(new Employee
                {
                    EmployeeNumber = number, UserId = uid, PositionTitle = "Officer", DepartmentId = Apm, SiteId = 2, GradeId = g5.Id, ReportsToUserId = boss,
                    EmploymentType = EmploymentType.Permanent, HireDate = Today.AddYears(-3), Status = EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
            return ((await db.Employees.SingleAsync(e => e.UserId == _esi)).Id, g5.Id);
        });
    }

    private static LeaveForm Form(int type, DateOnly start, DateOnly end, int? employeeId = null) =>
        new() { LeaveTypeId = type, StartDate = start, EndDate = end, Reason = "Family visit.", EmployeeId = employeeId };

    private async Task<int> ApplyAsync(LeaveForm form, bool withDocument = false)
    {
        using var doc = withDocument ? new MemoryStream("%PDF-1.4 test"u8.ToArray()) : null;
        var r = await RunLeave(s => s.ApplyAsync(form, doc, withDocument ? "note.pdf" : null));
        Assert.True(r.Succeeded, string.Join(" ", r.Errors));
        return r.Value;
    }

    private Task<LeaveRequest> RequestAsync(int id) => Db(db => db.LeaveRequests.SingleAsync(r => r.Id == id));

    private async Task<decimal> AnnualLeftAsync()
    {
        AsEsi();
        return (await RunLeave(s => s.MineAsync(Year)))!.Balances.Single(b => b.LeaveTypeId == Annual).Available;
    }

    [Fact]
    public async Task Leave_goes_to_the_line_manager_then_HR_and_counts_working_days_only()
    {
        await SetUpAsync();
        AsEsi();
        Assert.Equal(20, await AnnualLeftAsync()); // by grade
        // Monday to the next Monday: 6 weekdays, minus the holiday = 5 working days.
        var id = await ApplyAsync(Form(Annual, Monday, Monday.AddDays(7)));
        var r = await RequestAsync(id);
        Assert.Equal((LeaveStatus.ManagerApproval, _boss, 5m), (r.Status, r.ManagerUserId, r.Days));
        Assert.Equal(15, await AnnualLeftAsync()); // booked while waiting
        Assert.False((await RunLeave(s => s.ApproveAsync(id, null))).Succeeded); // not her own

        AsBoss();
        Assert.Equal(id, Assert.Single(await RunLeave(s => s.MyWorkAsync())).Id);
        Assert.True((await RunLeave(s => s.ApproveAsync(id, "Enjoy."))).Succeeded);
        Assert.Equal(LeaveStatus.HrApproval, (await RequestAsync(id)).Status);
        Assert.False((await RunLeave(s => s.ApproveAsync(id, null))).Succeeded); // HR's stage

        AsHrManager();
        Assert.Equal(id, Assert.Single(await RunLeave(s => s.MyWorkAsync())).Id);
        Assert.True((await RunLeave(s => s.ApproveAsync(id, null))).Succeeded);
        Assert.Equal(LeaveStatus.Approved, (await RequestAsync(id)).Status);
        var details = (await RunLeave(s => s.GetAsync(id)))!;
        Assert.Equal(Monday.AddDays(8), details.BackOn); // the Tuesday after
        Assert.Equal(15, await AnnualLeftAsync());

        // The boss sees it on the calendar of that month.
        AsBoss();
        var cal = await RunLeave(s => s.CalendarAsync(Year, 3, null));
        Assert.Contains(cal.Rows, row => row.Spans.Any(sp => sp.RequestId == id));
    }

    [Fact]
    public async Task The_checks_on_a_request()
    {
        await SetUpAsync();
        AsEsi();
        async Task<string> Fails(LeaveForm f)
        {
            var r = await RunLeave(s => s.ApplyAsync(f, null, null));
            Assert.False(r.Succeeded);
            return string.Join(" ", r.Errors);
        }
        Assert.Contains("Only 20 day(s)", await Fails(Form(Annual, Monday, Monday.AddDays(30)))); // more working days than the 20 left
        Assert.Contains("one year", await Fails(Form(Annual, new DateOnly(Year, 12, 30), new DateOnly(Year + 1, 1, 2))));
        Assert.Contains("weekends", await Fails(Form(Annual, Monday.AddDays(5), Monday.AddDays(6))));
        Assert.Contains("document", await Fails(Form(Sick, Monday, Monday.AddDays(4)))); // sick leave of more than 2 days
        Assert.Contains("days ago", await Fails(Form(Sick, Today.AddDays(-20), Today.AddDays(-19))));
        await ApplyAsync(Form(Sick, Monday, Monday.AddDays(4)), withDocument: true);
        Assert.Contains("overlap", await Fails(Form(Unpaid, Monday.AddDays(1), Monday.AddDays(1))));

        // Cancelled before it starts: the days are free again.
        var annual = await ApplyAsync(Form(Annual, Monday.AddDays(14), Monday.AddDays(18)));
        Assert.Equal(15, await AnnualLeftAsync());
        Assert.True((await RunLeave(s => s.CancelAsync(annual, "Plans changed."))).Succeeded);
        Assert.Equal(20, await AnnualLeftAsync());
    }

    [Fact]
    public async Task Unused_days_carry_forward_up_to_the_limit_and_HR_adjusts_balances()
    {
        await SetUpAsync();
        await Db(async db =>
        {
            db.LeaveBalances.Add(new LeaveBalance { EmployeeId = _esiId, LeaveTypeId = Annual, Year = Year - 1, Entitled = 20 });
            return await db.SaveChangesAsync();
        });
        AsEsi();
        var b = (await RunLeave(s => s.MineAsync(Year)))!.Balances.Single(x => x.LeaveTypeId == Annual);
        Assert.Equal((20m, 5m, 25m), (b.Entitled, b.CarriedForward, b.Available)); // 20 unused, at most 5 carried

        Assert.False((await RunLeave(s => s.AdjustAsync(_esiId, Annual, Year, 3, "Opening balance"))).Succeeded); // not HR
        AsHrManager();
        Assert.False((await RunLeave(s => s.AdjustAsync(_esiId, Annual, Year, 3, ""))).Succeeded); // a reason is required
        Assert.True((await RunLeave(s => s.AdjustAsync(_esiId, Annual, Year, -2, "Two days taken before GRSMS"))).Succeeded);
        Assert.Equal(23, await AnnualLeftAsync());
        AsHrManager();
        var all = await RunLeave(s => s.AllBalancesAsync(Annual, Year, null));
        Assert.Equal(23, all.Single(r => r.EmployeeId == _esiId).Balance.Available);
    }

    [Fact]
    public async Task When_the_line_manager_has_left_leave_goes_to_the_head_and_the_record_shows_leave_to_the_right_people()
    {
        await SetUpAsync();
        using (var scope = _db.NewScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Grsms.Infrastructure.Identity.ApplicationUser>>();
            var boss = (await users.FindByIdAsync(_boss))!;
            boss.IsActive = false; // the boss has left
            await users.UpdateAsync(boss);
        }
        AsEsi();
        var id = await ApplyAsync(Form(Annual, Monday, Monday.AddDays(1)));
        Assert.Equal((LeaveStatus.ManagerApproval, _hod), ((await RequestAsync(id)).Status, (await RequestAsync(id)).ManagerUserId));

        // The Leave tab of Esi's record: herself, her Head and HR; not a colleague.
        Assert.NotNull(await RunLeave(s => s.ForEmployeeAsync(_esiId)));
        As(_hod, Roles.HeadOfDepartment);
        Assert.Single((await RunLeave(s => s.ForEmployeeAsync(_esiId)))!.Requests);
        AsHrManager();
        Assert.NotNull(await RunLeave(s => s.ForEmployeeAsync(_esiId)));
        var colleague = await _db.CreateUserAsync("colleague@grel.test", Apm, Roles.Employee);
        As(colleague, Roles.Employee);
        Assert.Null(await RunLeave(s => s.ForEmployeeAsync(_esiId)));
    }

    [Fact]
    public async Task A_waiting_request_follows_the_employees_current_approver_and_goes_to_HR_when_there_is_none()
    {
        // Trust pass (1 Dec 2026, docs/46 T1 and §3.2, GREL's decision).
        await SetUpAsync();
        AsEsi();
        var id = await ApplyAsync(Form(Annual, Monday, Monday.AddDays(1)));
        Assert.Equal(_boss, (await RequestAsync(id)).ManagerUserId);
        Assert.Equal(0, await RunLeave(s => s.RefreshManagersAsync())); // nothing changed: nothing moves

        // 1. Esi gets a new line manager: the waiting request follows.
        var newBoss = await _db.CreateUserAsync("newboss@grel.test", Apm, Roles.Employee);
        await Db(async db => { (await db.Employees.FindAsync(_esiId))!.ReportsToUserId = newBoss; return await db.SaveChangesAsync(); });
        await RunLeave(s => s.RunDailyAsync(Today, remind: false));
        Assert.Equal((LeaveStatus.ManagerApproval, newBoss), ((await RequestAsync(id)).Status, (await RequestAsync(id)).ManagerUserId));
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: newboss@grel.test") && m.Contains("Leave to approve"));
        As(_boss, Roles.Employee);
        Assert.False((await RunLeave(s => s.ApproveAsync(id, null))).Succeeded); // the old boss no longer decides

        // 2. The new boss's account is switched off: the Head of Department decides, as for a new request.
        async Task SwitchOffAsync(string userId)
        {
            using var scope = _db.NewScope();
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Grsms.Infrastructure.Identity.ApplicationUser>>();
            var u = (await users.FindByIdAsync(userId))!;
            u.IsActive = false;
            await users.UpdateAsync(u);
        }
        await SwitchOffAsync(newBoss);
        await RunLeave(s => s.RunDailyAsync(Today, remind: false));
        Assert.Equal((LeaveStatus.ManagerApproval, _hod), ((await RequestAsync(id)).Status, (await RequestAsync(id)).ManagerUserId));

        // 3. Nobody left to decide stage 1: HR.
        await SwitchOffAsync(_hod);
        await RunLeave(s => s.RunDailyAsync(Today, remind: false));
        Assert.Equal(LeaveStatus.HrApproval, (await RequestAsync(id)).Status);
        Assert.Equal(3, await Db(db => db.LeaveRequestActions.CountAsync(x => x.LeaveRequestId == id && x.Action == LeaveAction.Reassigned)));

        AsHrManager();
        Assert.Equal(id, Assert.Single(await RunLeave(s => s.MyWorkAsync())).Id);
        Assert.True((await RunLeave(s => s.ApproveAsync(id, null))).Succeeded);
        Assert.Equal(LeaveStatus.Approved, (await RequestAsync(id)).Status);
    }

    [Fact]
    public void Annual_days_are_pro_rata_when_the_grade_changes_during_the_year()
    {
        // docs/46 §3.3 (GREL's decision). 2027 has 365 days: 1 Jan to 30 Jun = 181 days at 20, 1 Jul to 31 Dec = 184 days at 26.
        Assert.Equal(23m, LeaveWorkflow.ProRata(2027, [(new DateOnly(2026, 3, 1), 20m), (new DateOnly(2027, 7, 1), 26m)])); // 23.02
        Assert.Equal(20m, LeaveWorkflow.ProRata(2027, [(new DateOnly(2027, 5, 1), 20m)])); // joined in May: the full year, as before
        Assert.Equal(26m, LeaveWorkflow.ProRata(2028, [(new DateOnly(2026, 3, 1), 20m), (new DateOnly(2027, 7, 1), 26m)])); // the next year
        Assert.Equal(1m, LeaveWorkflow.ShareFrom(2027, new DateOnly(2026, 12, 1)));
        Assert.Equal(0m, LeaveWorkflow.ShareFrom(2027, new DateOnly(2028, 1, 1)));
    }

    [Fact]
    public async Task A_grade_change_gives_the_new_grades_days_pro_rata_for_the_rest_of_the_year()
    {
        // docs/46 §3.3: Esi (G5, 20 days) moves to G6 (26 days) on 1 July of the leave year.
        await SetUpAsync();
        var g6 = await Db(async db =>
        {
            var g = new Grade { Code = "G6", Name = "Principal Officer", SortOrder = 6 };
            db.Grades.Add(g);
            await db.SaveChangesAsync();
            db.LeaveGradeEntitlements.Add(new LeaveGradeEntitlement { LeaveTypeId = Annual, GradeId = g.Id, Days = 26 });
            await db.SaveChangesAsync();
            return g.Id;
        });
        var july = new DateOnly(Year, 7, 1);
        var share = LeaveWorkflow.ShareFrom(Year, july);
        var expected = 20 + LeaveWorkflow.HalfDays(6 * share);

        // A balance already open when the grade changes is adjusted, with a note.
        Assert.Equal(20, await AnnualLeftAsync());
        using (var scope = _db.NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<LeaveEntitlements>().OnGradeChangedAsync(_esiId, _g5, g6, july, "HR Manager");
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Common.Interfaces.IUnitOfWork>().SaveChangesAsync();
        }
        Assert.Equal(expected, await AnnualLeftAsync());
        Assert.Contains("pro rata", (await Db(db => db.LeaveBalances.SingleAsync(b => b.EmployeeId == _esiId && b.LeaveTypeId == Annual && b.Year == Year))).AdjustmentNote);

        // A balance opened after the change is worked out from the job history the same way.
        await Db(async db =>
        {
            db.EmployeeAssignments.AddRange(
                new EmployeeAssignment { EmployeeId = _esiId, EffectiveFrom = Today.AddYears(-3), EffectiveTo = july.AddDays(-1), PositionTitle = "Officer", DepartmentId = Apm, SiteId = 2, GradeId = _g5, Source = AssignmentSource.Registration },
                new EmployeeAssignment { EmployeeId = _esiId, EffectiveFrom = july, PositionTitle = "Officer", DepartmentId = Apm, SiteId = 2, GradeId = g6, Source = AssignmentSource.Update });
            return await db.SaveChangesAsync();
        });
        using (var scope = _db.NewScope())
        {
            var t = await Db(db => db.LeaveTypes.SingleAsync(x => x.Id == Annual));
            var e = await Db(db => db.Employees.SingleAsync(x => x.Id == _esiId));
            Assert.Equal(expected, await scope.ServiceProvider.GetRequiredService<LeaveEntitlements>().EntitledAsync(t, e, Year));
            Assert.Equal(26, await scope.ServiceProvider.GetRequiredService<LeaveEntitlements>().EntitledAsync(t, e, Year + 1));
        }
    }

    [Fact]
    public async Task HR_records_leave_approved_at_once_recalls_running_leave_and_nothing_shows_while_Leave_is_off()
    {
        await SetUpAsync();
        AsHrManager();
        var id = await ApplyAsync(Form(Annual, Monday, Monday.AddDays(4), _esiId));
        Assert.Equal(LeaveStatus.Approved, (await RequestAsync(id)).Status);
        Assert.Equal(16, await AnnualLeftAsync()); // 4 working days (the holiday is free)

        // Recall: leave running from 2 days ago to 5 days ahead; back at work tomorrow.
        var running = await Db(async db =>
        {
            var r = new LeaveRequest
            {
                Number = "LV-T-1", EmployeeId = _esiId, EmployeeUserId = _esi, EmployeeName = "Esi", EmployeeNumber = "GREL-L1", DepartmentId = Apm,
                LeaveTypeId = Unpaid, StartDate = Today.AddDays(-2), EndDate = Today.AddDays(5), Days = 6, Status = LeaveStatus.Approved,
                RaisedByUserId = _esi, StatusChangedAt = DateTime.UtcNow
            };
            db.LeaveRequests.Add(r);
            await db.SaveChangesAsync();
            return r.Id;
        });
        AsHrManager();
        Assert.False((await RunLeave(s => s.RecallAsync(running, Today.AddDays(1), ""))).Succeeded);
        Assert.True((await RunLeave(s => s.RecallAsync(running, Today.AddDays(1), "Urgent audit."))).Succeeded);
        var recalled = await RequestAsync(running);
        Assert.Equal((LeaveStatus.Recalled, 6m, Today), (recalled.Status, recalled.DaysBeforeRecall!.Value, recalled.EndDate));
        Assert.True(recalled.Days < 6);

        // Switched off (System settings → Modules in use).
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Settings.ISettingsStore>()
                .SaveAsync(new Dictionary<string, string?> { [Grsms.Domain.Settings.SettingCatalogue.LeaveModule] = "false" });
        AsEsi();
        Assert.Null(await RunLeave(s => s.MineAsync(Year)));
        Assert.False((await RunLeave(s => s.ApplyAsync(Form(Annual, Monday.AddDays(21), Monday.AddDays(22)), null, null))).Succeeded);
        AsHrManager();
        Assert.Empty(await RunLeave(s => s.MyWorkAsync()));
        Assert.Null(await RunLeave(s => s.GetAsync(id)));
    }
}
