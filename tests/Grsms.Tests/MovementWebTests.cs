using System.Net;
using System.Text.RegularExpressions;
using Grsms.Domain.Security;
using Grsms.Infrastructure.Identity;
using Grsms.Infrastructure.Persistence;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 31 (docs/43): the movement pages through the real web site. HR raises a promotion from the employee's record and
/// the HR Manager stage is next; the MD sees it in the list; an employee has no Movements link and cannot open the pages.
/// </summary>
public class MovementWebTests(GrsmsWebFactory factory) : IClassFixture<GrsmsWebFactory>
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
    public async Task Hr_raises_a_promotion_from_the_employee_record_and_others_cannot()
    {
        var staffId = await UserAsync("mv.staff@grel.test", Roles.Employee);
        int employeeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var e = new Grsms.Domain.Employees.Employee
            {
                EmployeeNumber = "GREL-MV-1", UserId = staffId, PositionTitle = "Storekeeper", DepartmentId = 1, SiteId = 1,
                HireDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-2), Status = Grsms.Domain.Employees.EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
            };
            db.Employees.Add(e);
            await db.SaveChangesAsync();
            employeeId = e.Id;
        }

        var hr = await SignedInAsync("mv.hra@grel.test", Roles.HrAdministrator);
        Assert.Contains("href=\"/Movements\"", await hr.GetStringAsync("/"));
        Assert.Contains($"/Movements/Raise?employeeId={employeeId}", await hr.GetStringAsync($"/Employees/Details/{employeeId}"));
        Assert.Contains("What kind of movement?", await hr.GetStringAsync($"/Movements/Raise?employeeId={employeeId}"));
        var formUrl = $"/Movements/Raise?employeeId={employeeId}&type=Promotion";
        var form = await hr.GetStringAsync(formUrl);
        Assert.Contains("New position", form);
        Assert.DoesNotContain("New contract end date", form); // a promotion does not change the contract

        var raised = await hr.PostFormAsync(formUrl, formUrl, new()
        {
            ["Type"] = "Promotion", ["ToPositionTitle"] = "Senior Storekeeper", ["EffectiveDate"] = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            ["Reason"] = "Promoted after the 2026 performance review."
        });
        Assert.Equal(HttpStatusCode.Redirect, raised.StatusCode);
        var details = raised.Headers.Location!.ToString();
        Assert.Matches(@"/Movements/Details/\d+", details);
        var page = await hr.GetStringAsync(details);
        Assert.Contains("Senior Storekeeper", page);
        Assert.Contains("Waiting for the Managing Director", page); // 1 Dec 2026: raised by HR, straight to the MD

        var md = await SignedInAsync("mv.md@grel.test", Roles.ManagingDirector);
        Assert.Contains("Senior Storekeeper", await md.GetStringAsync("/Movements?tab=all"));
        Assert.Equal(HttpStatusCode.OK, (await md.GetAsync("/")).StatusCode); // the home page lists movement tasks

        // The employee: no link, no pages while it is being approved, and no raising.
        var staff = factory.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await staff.SignInAsync("mv.staff@grel.test", Password)).StatusCode);
        Assert.DoesNotContain("href=\"/Movements\"", await staff.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync(details)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync($"/Movements/Raise?employeeId={employeeId}")).StatusCode);
        Assert.DoesNotContain("Senior Storekeeper", await staff.GetStringAsync("/Movements?tab=all"));
    }
}
