using Grsms.Application.Employees;
using Grsms.Domain.Employees;
using Grsms.Domain.Security;
using Grsms.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// 30 November 2026 (docs/42): My team. Who is on a manager's team, and that the page never lets anyone open a record they
/// could not open before.
/// </summary>
public class TeamServiceTests : OnboardingTestBase
{
    private string _lineManager = "";
    private int _numbers;

    private async Task<T> RunTeam<T>(Func<TeamService, Task<T>> call)
    {
        using var scope = _db.NewScope();
        return await call(scope.ServiceProvider.GetRequiredService<TeamService>());
    }

    private Task<int> EmployeeAsync(string userId, int department, string? reportsTo, EmployeeStatus status = EmployeeStatus.Active,
        DateOnly? contractEnd = null) => Db(async db =>
    {
        var e = new Employee
        {
            EmployeeNumber = $"GREL-T{++_numbers}", UserId = userId, PositionTitle = "Officer", DepartmentId = department,
            SiteId = 2, ReportsToUserId = reportsTo, HireDate = Today.AddYears(-2), Status = status, StatusChangedAt = DateTime.UtcNow,
            ContractEndDate = contractEnd
        };
        db.Employees.Add(e);
        await db.SaveChangesAsync();
        return e.Id;
    });

    /// <summary>
    /// The HOD heads APM. In APM: the line manager (no line manager of their own), Abena (reports to the line manager), Yaw (no
    /// line manager; contract ends in 20 days), a separated employee and the HOD's own record. In IT: Efua, whose line manager
    /// is the APM HOD.
    /// </summary>
    private async Task<(int Manager, int Abena, int Yaw, int Gone, int Efua)> TeamAsync()
    {
        _lineManager = await _db.CreateUserAsync("linemanager@grel.test", Apm, Roles.Employee);
        var abena = await _db.CreateUserAsync("abena@grel.test", Apm, Roles.Employee);
        var yaw = await _db.CreateUserAsync("yaw@grel.test", Apm, Roles.Employee);
        var gone = await _db.CreateUserAsync("gone@grel.test", Apm, Roles.Employee);
        var efua = await _db.CreateUserAsync("efua@grel.test", It, Roles.Employee);
        var ids = (await EmployeeAsync(_lineManager, Apm, null),
            await EmployeeAsync(abena, Apm, _lineManager),
            await EmployeeAsync(yaw, Apm, null, contractEnd: Today.AddDays(20)),
            await EmployeeAsync(gone, Apm, null, EmployeeStatus.Separated),
            await EmployeeAsync(efua, It, _hod));
        await EmployeeAsync(_hod, Apm, null); // the HOD's own record: never on their own team
        return ids;
    }

    [Fact]
    public async Task A_head_of_department_sees_the_department_and_their_direct_reports_never_themself_or_separated_staff()
    {
        var t = await TeamAsync();
        As(_hod, Roles.HeadOfDepartment);

        Assert.Equal(4, await RunTeam(s => s.CountAsync())); // line manager, Abena, Yaw (APM) and Efua (IT, reports to the HOD)

        var dept = (await RunTeam(s => s.GetAsync(null, Today)))!;
        Assert.Equal(TeamService.Department, dept.Scope);
        Assert.True(dept.HeadsDepartments);
        Assert.Equal(["abena", "linemanager", "yaw"], dept.Members.Select(m => m.Name).OrderBy(n => n));
        Assert.Equal((3, 3), (dept.DepartmentCount, dept.DirectCount));
        Assert.All(dept.Members, m => Assert.True(m.CanOpen)); // their own department: they could already open these records
        Assert.False(dept.Members.Single(m => m.EmployeeId == t.Abena).IsDirect); // Abena reports to the line manager

        // Contracts ending soon, across the whole team.
        Assert.Equal(t.Yaw, Assert.Single(dept.ContractsEnding).EmployeeId);

        // Direct reports: people without a line manager in APM, and Efua in IT, whose record the HOD still cannot open.
        var direct = (await RunTeam(s => s.GetAsync(TeamService.Direct, Today)))!;
        Assert.Equal(TeamService.Direct, direct.Scope);
        Assert.Equal([t.Manager, t.Yaw, t.Efua], direct.Members.Select(m => m.EmployeeId).Order());
        var efua = direct.Members.Single(m => m.EmployeeId == t.Efua);
        Assert.False(efua.CanOpen);
        Assert.False(efua.HasPhoto);
        Assert.DoesNotContain(direct.Members, m => m.EmployeeId == t.Gone);
    }

    [Fact]
    public async Task A_line_manager_sees_only_their_direct_reports_without_links_to_records()
    {
        var t = await TeamAsync();
        As(_lineManager, Roles.Employee);

        Assert.Equal(1, await RunTeam(s => s.CountAsync()));
        var team = (await RunTeam(s => s.GetAsync(TeamService.Department, Today)))!; // asking for a department they do not head
        Assert.Equal(TeamService.Direct, team.Scope);
        Assert.False(team.HeadsDepartments);
        var abena = Assert.Single(team.Members);
        Assert.Equal((t.Abena, false, true), (abena.EmployeeId, abena.CanOpen, abena.IsDirect));
        Assert.Empty(team.ProbationWork);
        Assert.Empty(team.NewStarters);
    }

    [Fact]
    public async Task Someone_who_manages_nobody_has_no_team()
    {
        await TeamAsync();
        As(_staff, Roles.Employee);
        Assert.Equal(0, await RunTeam(s => s.CountAsync()));
        Assert.Null(await RunTeam(s => s.GetAsync(null, Today)));
    }
}
