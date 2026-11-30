using System.Net;
using Grsms.Domain.Security;
using Grsms.Infrastructure.Identity;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// UI clean-up batch 2 (30 Nov 2026): the top-bar search looks across the lists each person may open (requests, vacancies,
/// candidates, employees). HR finds an employee by name or number; an employee without those lists gets no sections;
/// candidates have no search at all.
/// </summary>
public class SearchWebTests(GrsmsWebFactory factory) : IClassFixture<GrsmsWebFactory>
{
    private const string Password = "Test#Pass2026";

    private async Task<HttpClient> SignedInAsync(string email, params string[] roles)
    {
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByEmailAsync(email) is null)
            {
                var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = email.Split('@')[0], DepartmentId = 1, CreatedAt = DateTime.UtcNow };
                Assert.True((await users.CreateAsync(user, Password)).Succeeded);
                await users.AddToRolesAsync(user, roles);
            }
        }
        var client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SignInAsync(email, Password)).StatusCode);
        return client;
    }

    [Fact]
    public async Task Staff_search_across_the_lists_they_may_open()
    {
        var hr = await SignedInAsync("s.hrm@grel.test", Roles.HrManager);

        // The box is in the top bar and sends to the search page.
        var home = await hr.GetStringAsync("/");
        Assert.Contains("action=\"/Search\"", home);

        Assert.Equal(HttpStatusCode.Redirect, (await hr.PostFormAsync("/Employees/Register", "/Employees/Register", new()
        {
            ["FullName"] = "Kwabena Searchable", ["Email"] = "k.searchable@grel.test", ["EmployeeNumber"] = "GREL-4242", ["PositionTitle"] = "Storekeeper",
            ["DepartmentId"] = "1", ["SiteId"] = "1", ["EmploymentType"] = "Permanent", ["HireDate"] = "2019-03-01", ["Status"] = "Active"
        })).StatusCode);

        var byName = await hr.GetStringAsync("/Search?q=Searchable");
        Assert.Contains("Kwabena Searchable", byName);
        Assert.Contains("GREL-4242", byName);
        Assert.Contains("/Employees/Details/", byName);
        Assert.Contains("No recruitment requests match.", byName); // HR may open requests: the section is named, empty

        Assert.Contains("Kwabena Searchable", await hr.GetStringAsync("/Search?q=4242"));

        // Batch 3: every list has the same filter card (and PrimaryActionCheck keeps its Filter button outline).
        // Batch 4: on a phone the filters fold and the table becomes cards (js/site.js + site.css, keyed on these classes).
        foreach (var list in new[] { "/RecruitmentRequests", "/Vacancies", "/Applications", "/Employees", "/Probation", "/TalentPool", "/PersonnelFiles" })
        {
            var html = await hr.GetStringAsync(list);
            Assert.Contains("filter-bar", html);
            if (list != "/Employees" && list != "/TalentPool") Assert.Contains("table-stack", html); // these two open as cards already
        }
        Assert.Contains("Nothing matches", await hr.GetStringAsync("/Search?q=zzqqxx"));

        // An employee may open (their own) recruitment requests, not the employee list: the employee is not found.
        var employee = await SignedInAsync("s.emp@grel.test", Roles.Employee);
        var mine = await employee.GetStringAsync("/Search?q=Searchable");
        Assert.DoesNotContain("Kwabena Searchable", mine);
        Assert.Contains("Nothing matches", mine);

        // Candidates: no box, and the page refuses.
        var candidate = await SignedInAsync("s.cand@grel.test", Roles.Candidate);
        Assert.DoesNotContain("action=\"/Search\"", await candidate.GetStringAsync("/MyApplications"));
        Assert.Contains("/Account/AccessDenied", (await candidate.GetAsync("/Search?q=a")).Headers.Location!.ToString());
    }
}
