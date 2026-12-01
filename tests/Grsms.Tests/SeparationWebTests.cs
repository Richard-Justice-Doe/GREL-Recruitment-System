using System.Net;
using Grsms.Domain.Security;
using Grsms.Infrastructure.Identity;
using Grsms.Infrastructure.Persistence;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 33 (docs/44): the separation pages through the real web site. An employee hands in their resignation from My profile
/// and sees it; HR records a retirement from the employee record and it goes to the MD; the MD sees both; the employee cannot
/// record anyone else's separation.
/// </summary>
public class SeparationWebTests(GrsmsWebFactory factory) : IClassFixture<GrsmsWebFactory>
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

    private async Task<int> EmployeeAsync(string userId, string number)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var e = new Grsms.Domain.Employees.Employee
        {
            EmployeeNumber = number, UserId = userId, PositionTitle = "Storekeeper", DepartmentId = 1, SiteId = 1,
            HireDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-3), Status = Grsms.Domain.Employees.EmployeeStatus.Active, StatusChangedAt = DateTime.UtcNow
        };
        db.Employees.Add(e);
        await db.SaveChangesAsync();
        return e.Id;
    }

    [Fact]
    public async Task An_employee_resigns_from_their_profile_and_HR_records_a_retirement_from_the_employee_record()
    {
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var staffId = await UserAsync("sp.staff@grel.test", Roles.Employee);
        var staffEmployee = await EmployeeAsync(staffId, "GREL-SP-1");
        var retireeEmployee = await EmployeeAsync(await UserAsync("sp.retiree@grel.test", Roles.Employee), "GREL-SP-2");

        // The employee: "Leaving GREL?" on My profile, then the resignation form (resignation only).
        var staff = await SignedInAsync("sp.staff@grel.test", Roles.Employee);
        Assert.Contains("/Separations/Resign", await staff.GetStringAsync("/Profile"));
        Assert.DoesNotContain("href=\"/Separations\"", await staff.GetStringAsync("/")); // no list for a plain employee
        var formUrl = $"/Separations/Raise?employeeId={staffEmployee}";
        Assert.Contains("Hand in my resignation", await staff.GetStringAsync(formUrl));
        var resigned = await staff.PostFormAsync(formUrl, formUrl, new()
        {
            ["Type"] = "Resignation", ["ResignationReason"] = "BetterOffer", ["NoticeDate"] = today,
            ["LastWorkingDay"] = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd"), ["Reason"] = "I have accepted a position in Accra."
        });
        Assert.Equal(HttpStatusCode.Redirect, resigned.StatusCode);
        var mine = resigned.Headers.Location!.ToString();
        Assert.Contains("Withdraw my resignation", await staff.GetStringAsync(mine));
        Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync($"/Separations/Raise?employeeId={retireeEmployee}")).StatusCode);

        // HR: the menu link, the button on the employee record, the type choice and the form; straight to the MD.
        var hr = await SignedInAsync("sp.hra@grel.test", Roles.HrAdministrator);
        Assert.Contains("href=\"/Separations\"", await hr.GetStringAsync("/"));
        Assert.Contains($"/Separations/Raise?employeeId={retireeEmployee}", await hr.GetStringAsync($"/Employees/Details/{retireeEmployee}"));
        Assert.Contains("Why is the employee leaving?", await hr.GetStringAsync($"/Separations/Raise?employeeId={retireeEmployee}"));
        var retireUrl = $"/Separations/Raise?employeeId={retireeEmployee}&type=Retirement";
        var raised = await hr.PostFormAsync(retireUrl, retireUrl, new()
        {
            ["Type"] = "Retirement", ["NoticeDate"] = today, ["LastWorkingDay"] = DateTime.UtcNow.AddDays(60).ToString("yyyy-MM-dd"),
            ["Reason"] = "Reaches the retirement age of 60 in January."
        });
        Assert.Equal(HttpStatusCode.Redirect, raised.StatusCode);
        Assert.Contains("Waiting for the Managing Director", await hr.GetStringAsync(raised.Headers.Location!.ToString()));

        // The MD sees the retirement waiting for them, and the Home page lists it.
        var md = await SignedInAsync("sp.md@grel.test", Roles.ManagingDirector);
        var list = await md.GetStringAsync("/Separations?tab=waiting");
        Assert.Contains("GREL-SP-2", list);
        Assert.Contains("Retirement to approve", await md.GetStringAsync("/"));
    }
}
