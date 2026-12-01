using System.Net;
using Grsms.Domain.Security;
using Grsms.Infrastructure.Identity;
using Grsms.Infrastructure.Persistence;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 30 (docs/45): the leave pages through the real web site. An employee opens My leave and applies; their line manager
/// has the Leave link and approves; HR opens the balances (and CSV), the calendar and Leave setup.
/// </summary>
public class LeaveWebTests(GrsmsWebFactory factory) : IClassFixture<GrsmsWebFactory>
{
    private const string Password = "Test#Pass2026";

    private async Task<string> UserAsync(string email, params string[] roles)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(email) is { } existing) return existing.Id;
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = email.Split('@')[0], DepartmentId = 1, CreatedAt = DateTime.UtcNow };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        await users.AddToRolesAsync(user, roles);
        return user.Id;
    }

    private async Task<HttpClient> SignedInAsync(string email, params string[] roles)
    {
        await UserAsync(email, roles);
        var client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SignInAsync(email, Password)).StatusCode);
        return client;
    }

    [Fact]
    public async Task An_employee_applies_their_manager_approves_and_HR_sees_balances_and_setup()
    {
        var bossId = await UserAsync("lv.boss@grel.test", Roles.Employee);
        var staffId = await UserAsync("lv.staff@grel.test", Roles.Employee);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            foreach (var (uid, number, manager) in new[] { (bossId, "GREL-LV-0", (string?)null), (staffId, "GREL-LV-1", bossId) })
                db.Employees.Add(new Grsms.Domain.Employees.Employee
                {
                    EmployeeNumber = number, UserId = uid, PositionTitle = "Clerk", DepartmentId = 1, SiteId = 1, ReportsToUserId = manager,
                    HireDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-2), Status = Grsms.Domain.Employees.EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
                });
            await db.SaveChangesAsync();
        }

        // The employee: My leave in the menu, the balances, the form, and a request sent to the line manager.
        var staff = await SignedInAsync("lv.staff@grel.test", Roles.Employee);
        var home = await staff.GetStringAsync("/");
        Assert.Contains("href=\"/Leave/Mine\"", home);
        Assert.DoesNotContain("href=\"/Leave\"", home); // approves nobody's leave
        Assert.Contains("Annual leave", await staff.GetStringAsync("/Leave/Mine"));
        var next = DateTime.UtcNow.AddDays(30);
        while (next.DayOfWeek != DayOfWeek.Monday) next = next.AddDays(1);
        var applied = await staff.PostFormAsync("/Leave/Apply", "/Leave/Apply", new()
        {
            ["LeaveTypeId"] = "2", ["StartDate"] = next.ToString("yyyy-MM-dd"), ["EndDate"] = next.AddDays(1).ToString("yyyy-MM-dd"), ["Reason"] = "Wedding."
        });
        Assert.Equal(HttpStatusCode.Redirect, applied.StatusCode);
        var details = applied.Headers.Location!.ToString();
        Assert.Contains("Line manager approval", await staff.GetStringAsync(details));

        // The line manager: the Leave link, the request waiting, approve.
        var boss = await SignedInAsync("lv.boss@grel.test", Roles.Employee);
        Assert.Contains("href=\"/Leave\"", await boss.GetStringAsync("/"));
        Assert.Contains("GREL-LV-1", await boss.GetStringAsync("/Leave?tab=waiting"));
        Assert.Equal(HttpStatusCode.Redirect, (await boss.PostFormAsync(details, details.Replace("/Details/", "/Approve/"), new())).StatusCode);
        Assert.Contains("HR approval", await boss.GetStringAsync(details));

        // HR: balances (and CSV), the calendar and Leave setup.
        var hr = await SignedInAsync("lv.hrm@grel.test", Roles.HrManager);
        Assert.Contains("GREL-LV-1", await hr.GetStringAsync("/Leave?tab=waiting"));
        Assert.Contains("GREL-LV-1", await hr.GetStringAsync("/Leave/Balances"));
        var csv = await hr.GetAsync("/Leave/Balances?format=csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.OK, (await hr.GetAsync($"/Leave/Calendar?year={next.Year}&month={next.Month}")).StatusCode);
        var setup = await hr.GetStringAsync("/LeaveSetup");
        Assert.Contains("Maternity leave", setup);
        Assert.Contains("Public holidays", setup);
    }
}
