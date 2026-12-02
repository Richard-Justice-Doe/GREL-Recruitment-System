using System.Net;
using System.Text.RegularExpressions;
using Grsms.Domain.Security;
using Grsms.Infrastructure.Identity;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Phase 28 (docs/30): the employee pages through the real web site: the HR Manager adds a grade, registers an existing
/// employee and updates their job; a Recruitment Officer can look but not register; an employee cannot open the list.
/// </summary>
public class EmployeeWebTests(GrsmsWebFactory factory) : IClassFixture<GrsmsWebFactory>
{
    private const string Password = "Test#Pass2026";

    private async Task UserAsync(string email, params string[] roles)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(email) is not null) return;
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = email.Split('@')[0], DepartmentId = 1, CreatedAt = DateTime.UtcNow };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        await users.AddToRolesAsync(user, roles);
    }

    private async Task<HttpClient> SignedInAsync(string email, params string[] roles)
    {
        await UserAsync(email, roles);
        var client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SignInAsync(email, Password)).StatusCode);
        return client;
    }

    [Fact]
    public async Task Hr_registers_an_existing_employee_and_updates_their_job()
    {
        var hr = await SignedInAsync("e.hrm@grel.test", Roles.HrManager);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");

        // A grade, from the Administration page.
        Assert.Contains("/Grades", await hr.GetStringAsync("/Administration"));
        Assert.Equal(HttpStatusCode.Redirect, (await hr.PostFormAsync("/Grades/Create", "/Grades/Create",
            new() { ["Code"] = "G7", ["Name"] = "Manager", ["SortOrder"] = "7", ["IsActive"] = "true" })).StatusCode);
        var gradeId = Regex.Match(await hr.GetStringAsync("/Grades"), @"/Grades/Edit/(\d+)").Groups[1].Value;

        // The menu and the list.
        var list = await hr.GetStringAsync("/Employees");
        Assert.Contains("Register existing employee", list);
        Assert.Contains("Import from Excel or CSV", list);

        var created = await hr.PostFormAsync("/Employees/Register", "/Employees/Register", new()
        {
            ["FullName"] = "Esi Quaye", ["Email"] = "e.quaye@grel.test", ["EmployeeNumber"] = "GREL-0777", ["PositionTitle"] = "Payroll Officer",
            ["DepartmentId"] = "1", ["SiteId"] = "1", ["EmploymentType"] = "Permanent", ["HireDate"] = "2017-02-01", ["Status"] = "Active"
        });
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var detailsUrl = created.Headers.Location!.ToString();
        var id = Regex.Match(detailsUrl, @"/Employees/Details/(\d+)").Groups[1].Value;
        var page = await hr.GetStringAsync(detailsUrl);
        Assert.Contains("Esi Quaye", page);
        Assert.Contains("GREL-0777", page);
        Assert.Contains("Hired before GRSMS", page);

        // Update the job: the history gets a second line.
        var form = await hr.GetStringAsync($"/Employees/UpdateJob/{id}");
        var version = Regex.Match(form, @"name=""Version"" value=""([^""]+)""").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await hr.PostFormAsync($"/Employees/UpdateJob/{id}", $"/Employees/UpdateJob/{id}", new()
        {
            ["Version"] = version, ["EffectiveFrom"] = today, ["PositionTitle"] = "Payroll Officer", ["DepartmentId"] = "1", ["SiteId"] = "1",
            ["GradeId"] = gradeId, ["EmploymentType"] = "Permanent", ["Note"] = "Grade given in the 2026 grading exercise."
        })).StatusCode);
        page = await hr.GetStringAsync(detailsUrl);
        Assert.Contains("G7: Manager", page);
        Assert.Contains("Grade given in the 2026 grading exercise.", page);

        // 17 Nov 2026: the directory (cards by default, a list on request) and the profile workspace.
        var grid = await hr.GetStringAsync("/Employees");
        Assert.Contains("emp-card", grid);
        Assert.Contains("% complete", grid);
        Assert.Contains(">EQ</span>", grid); // initials while there is no photo
        Assert.Contains("emp-avatar-sm", await hr.GetStringAsync("/Employees?view=list"));
        Assert.Contains("Pending actions", page);
        Assert.Contains("data-section=\"Organisation\"", page);
        Assert.Contains("Hired before GRSMS: personal details are not in GRSMS yet", page);
        Assert.Contains("Employee report", await hr.GetStringAsync($"/Employees/Report/{id}"));

        // A photo, through the profile's form: then shown instead of the initials.
        var profile = await hr.GetStringAsync(detailsUrl);
        var token = Regex.Match(profile, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var png = new ByteArrayContent(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        png.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        var upload = new MultipartFormDataContent { { new StringContent(WebUtility.HtmlDecode(token)), "__RequestVerificationToken" }, { png, "photo", "esi.png" } };
        Assert.Equal(HttpStatusCode.Redirect, (await hr.PostAsync($"/Employees/UploadPhoto/{id}", upload)).StatusCode);
        var photo = await hr.GetAsync($"/Employees/Photo/{id}");
        Assert.Equal("image/png", photo.Content.Headers.ContentType!.MediaType);
        Assert.Contains($"/Employees/Photo/{id}", await hr.GetStringAsync("/Employees"));

        // The CSV template.
        var template = await hr.GetAsync("/Employees/ImportTemplate");
        Assert.Equal("text/csv", template.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("employeeId,firstName,lastName,fullName,departmentId,departmentName",(await template.Content.ReadAsStringAsync()).TrimStart('﻿'));

        // A Recruitment Officer can look, but not register or update.
        var ro = await SignedInAsync("e.ro@grel.test", Roles.RecruitmentOfficer);
        Assert.Contains("Esi Quaye", await ro.GetStringAsync("/Employees"));
        Assert.DoesNotContain("Register existing employee", await ro.GetStringAsync("/Employees"));
        Assert.Contains("/Account/AccessDenied", (await ro.GetAsync("/Employees/Register")).Headers.Location!.ToString());
        Assert.Contains("/Account/AccessDenied", (await ro.GetAsync($"/Employees/UpdateJob/{id}")).Headers.Location!.ToString());
        Assert.Contains("/Account/AccessDenied", (await ro.GetAsync("/Grades")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task Employees_cannot_open_the_employee_list()
    {
        var employee = await SignedInAsync("e.employee@grel.test", Roles.Employee);
        Assert.Contains("/Account/AccessDenied", (await employee.GetAsync("/Employees")).Headers.Location!.ToString());
        Assert.DoesNotContain("/Employees\"", await employee.GetStringAsync("/"));
    }

    /// <summary>30 Nov 2026 (docs/42): My team, for a Head of Department; refused to someone who manages nobody.</summary>
    [Fact]
    public async Task A_head_of_department_opens_my_team_and_staff_without_a_team_cannot()
    {
        const int department = 7;
        await UserAsync("t.hod@grel.test", Roles.HeadOfDepartment);
        await UserAsync("t.member@grel.test", Roles.Employee);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Grsms.Infrastructure.Persistence.ApplicationDbContext>();
            var hodId = db.Users.Single(u => u.Email == "t.hod@grel.test").Id;
            var member = db.Users.Single(u => u.Email == "t.member@grel.test");
            member.FullName = "Adwoa Team";
            db.Users.Single(u => u.Id == hodId).DepartmentId = department;
            member.DepartmentId = department;
            (await db.Departments.FindAsync(department))!.HeadOfDepartmentUserId = hodId;
            db.Employees.Add(new Grsms.Domain.Employees.Employee
            {
                EmployeeNumber = "GREL-TEAM-1", UserId = member.Id, PositionTitle = "Storekeeper", DepartmentId = department, SiteId = 1,
                HireDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-1), Status = Grsms.Domain.Employees.EmployeeStatus.OnProbation,
                StatusChangedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var hod = await SignedInAsync("t.hod@grel.test", Roles.HeadOfDepartment);
        Assert.Contains("href=\"/Team\"", await hod.GetStringAsync("/"));
        var page = await hod.GetStringAsync("/Team");
        Assert.Contains("My team", page);
        Assert.Contains("Adwoa Team", page);
        Assert.Contains("Storekeeper", page);
        Assert.Contains("On probation", page);

        var nobody = await SignedInAsync("t.nobody@grel.test", Roles.Employee);
        Assert.DoesNotContain("href=\"/Team\"", await nobody.GetStringAsync("/"));
        Assert.Contains("/Account/AccessDenied", (await nobody.GetAsync("/Team")).Headers.Location!.ToString());
    }
}
