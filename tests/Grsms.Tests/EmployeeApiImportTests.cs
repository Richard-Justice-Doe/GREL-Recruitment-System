using Grsms.Application.Employees;
using Grsms.Application.Settings;
using Grsms.Domain.Employees;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Settings;
using Grsms.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// 2 Dec 2026: Administration → Employee API → "Import into Employees". The Data Hub's records (employeeId, fullName, departmentName,
/// siteName, jobTitle, employmentType, employmentStatus, dateEmployed, dateExited, managerN1, email…) become employee records:
/// new people are added without an email, staff already in GRSMS get their job details brought up to date, leavers are never
/// added or separated automatically, and a wrong row is skipped with its reason without stopping the others.
/// </summary>
public class EmployeeApiImportTests : OnboardingTestBase
{
    private async Task<EmployeeApiImportResult> ImportAsync(params Dictionary<string, string>[] records)
    {
        using var scope = _db.NewScope();
        return await scope.ServiceProvider.GetRequiredService<EmployeeService>().ImportFromApiAsync(records);
    }

    private Task<(string Dept, string OtherDept, string Site)> NamesAsync() => Db(async db =>
        ((await db.Departments.SingleAsync(d => d.Id == Apm)).Name, (await db.Departments.SingleAsync(d => d.Id == It)).Name,
         (await db.Sites.SingleAsync(s => s.Id == 2)).Name));

    private static Dictionary<string, string> Person(string id, string first, string last, string email, string dept, string site, string job,
        string managerN1 = "", string type = "Permanent", string status = "Active", string hired = "2019-03-01T00:00:00", string exited = "") =>
        new()
        {
            ["employeeId"] = id, ["firstName"] = first, ["lastName"] = last, ["fullName"] = $"{first} {last}", ["departmentId"] = "", ["departmentName"] = dept,
            ["siteId"] = "", ["siteName"] = site, ["jobTitle"] = job, ["employmentType"] = type, ["employmentStatus"] = status, ["dateEmployed"] = hired,
            ["dateExited"] = exited, ["gender"] = "F", ["managerN1"] = managerN1, ["manager"] = "", ["isManager"] = "false", ["email"] = email
        };

    [Fact]
    public async Task New_people_are_added_without_emails_and_wrong_rows_are_skipped_with_the_reason()
    {
        AsHrManager();
        var (dept, _, site) = await NamesAsync();
        var mailsBefore = _db.SentEmails().Count;

        var result = await ImportAsync(
            Person("dh-100", "Ama", "Mensah", "a.mensah@grel.test", dept, site, "Field Officer", managerN1: "DH-101", type: "Contract", status: "Probation"),
            Person("DH-101", "Kofi", "Owusu", "k.owusu@grel.test", dept, site, "Estate Manager"),
            Person("DH-102", "Yaw", "Boateng", "y.boateng@grel.test", "No Such Department", site, "Driver"),
            Person("DH-103", "Efua", "Asante", "e.asante@grel.test", dept, site, "Clerk", exited: "2025-06-30"),
            Person("DH-104", "Abena", "Ofori", "", dept, site, "Clerk"),
            Person("DH-101", "Kofi", "Twice", "k.twice@grel.test", dept, site, "Clerk"));

        Assert.Null(result.Error);
        Assert.Equal((2, 0, 0), (result.Added, result.Updated, result.Unchanged));
        Assert.Equal(4, result.Skipped.Count);
        Assert.Contains(result.Skipped, s => s.StartsWith("Yaw Boateng (DH-102)") && s.Contains("no active department 'No Such Department'"));
        Assert.Contains(result.Skipped, s => s.StartsWith("Efua Asante (DH-103)") && s.Contains("has left GREL"));
        Assert.Contains(result.Skipped, s => s.StartsWith("Abena Ofori (DH-104)") && s.Contains("no email"));
        Assert.Contains(result.Skipped, s => s.Contains("appears twice"));

        var ama = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-100"));
        var kofi = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-101"));
        Assert.Equal((EmploymentType.FixedTermContract, EmployeeStatus.OnProbation, new DateOnly(2019, 3, 1), Apm, 2),
            (ama.EmploymentType, ama.Status, ama.HireDate, ama.DepartmentId, ama.SiteId));
        Assert.Equal(kofi.UserId, ama.ReportsToUserId); // the manager came later in the same list
        Assert.Equal("Ama Mensah", await Db(db => db.Users.Where(u => u.Id == ama.UserId).Select(u => u.FullName).SingleAsync()));
        Assert.Equal(mailsBefore, _db.SentEmails().Count); // no email to anyone

        // They are in the Employees list.
        using var scope = _db.NewScope();
        Assert.Equal(2, (await scope.ServiceProvider.GetRequiredService<EmployeeService>().SearchAsync(new EmployeeFilter())).TotalCount);
    }

    [Fact]
    public async Task Staff_already_in_GRSMS_are_brought_up_to_date_and_leavers_are_only_reported()
    {
        AsHrManager();
        var (dept, otherDept, site) = await NamesAsync();
        await ImportAsync(Person("DH-200", "Kwame", "Asare", "k.asare@grel.test", dept, site, "Clerk"),
            Person("DH-201", "Akua", "Darko", "a.darko@grel.test", dept, site, "Clerk"));

        // The same list again: nothing to do.
        var again = await ImportAsync(Person("DH-200", "Kwame", "Asare", "k.asare@grel.test", dept, site, "Clerk"),
            Person("DH-201", "Akua", "Darko", "a.darko@grel.test", dept, site, "Clerk"));
        Assert.Equal((0, 0, 2), (again.Added, again.Updated, again.Unchanged));

        // Kwame is promoted and moved; Akua has left according to the Data Hub.
        var changed = await ImportAsync(Person("DH-200", "Kwame", "Asare", "k.asare@grel.test", otherDept, site, "Senior Clerk", managerN1: "DH-201", type: "Temporary"),
            Person("DH-201", "Akua", "Darko", "a.darko@grel.test", dept, site, "Clerk", status: "Exited"));
        Assert.Equal((0, 1, 0), (changed.Added, changed.Updated, changed.Unchanged));
        Assert.Contains("Akua Darko (DH-201) has left GREL", Assert.Single(changed.Notes));

        var kwame = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-200"));
        var akua = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-201"));
        Assert.Equal(("Senior Clerk", It, EmploymentType.Temporary, akua.UserId), (kwame.PositionTitle, kwame.DepartmentId, kwame.EmploymentType, kwame.ReportsToUserId));
        Assert.NotEqual(EmployeeStatus.Separated, akua.Status); // never separated automatically
        var history = await Db(db => db.EmployeeAssignments.Where(a => a.EmployeeId == kwame.Id).OrderBy(a => a.Id).ToListAsync());
        Assert.Equal(2, history.Count);
        Assert.Equal((AssignmentSource.Update, "Updated from the Employee API (Data Hub).", (DateOnly?)null), (history[1].Source, history[1].Note, history[1].EffectiveTo));
        Assert.NotNull(history[0].EffectiveTo);
        Assert.Equal(It, await Db(db => db.Users.Where(u => u.Id == kwame.UserId).Select(u => u.DepartmentId).SingleAsync())); // the account moved too
    }

    [Fact]
    public async Task Nothing_happens_while_the_module_is_off_or_without_Manage_employees()
    {
        var (dept, _, site) = await NamesAsync();
        As(_hod, Domain.Security.Roles.HeadOfDepartment);
        Assert.NotNull((await ImportAsync(Person("DH-300", "Esi", "Quaye", "e.quaye@grel.test", dept, site, "Clerk"))).Error);

        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<ISettingsStore>().SaveAsync(new Dictionary<string, string?> { [SettingCatalogue.EmployeeApiImportModule] = "false" });
        AsHrManager();
        var off = await ImportAsync(Person("DH-300", "Esi", "Quaye", "e.quaye@grel.test", dept, site, "Clerk"));
        Assert.Contains("switched off", off.Error);
        Assert.Equal(0, await Db(db => db.Employees.CountAsync()));
    }

    [Fact]
    public async Task A_staff_category_counts_as_Permanent_and_people_without_a_site_get_the_default_site()
    {
        AsHrManager();
        var (dept, _, site) = await NamesAsync();

        // No default site yet: skipped with a pointer to the setting.
        var before = await ImportAsync(Person("DH-400", "Ekow", "Mensah", "e.mensah@grel.test", dept, "", "Clerk", type: "Junior"));
        Assert.Contains("set a default site", Assert.Single(before.Skipped));

        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<ISettingsStore>().SaveAsync(new Dictionary<string, string?> { [SettingCatalogue.EmployeeApiDefaultSite] = site });
        var after = await ImportAsync(Person("DH-400", "Ekow", "Mensah", "e.mensah@grel.test", dept, "", "Clerk", type: "Junior"),
            Person("DH-401", "Adjoa", "Mensah", "a.mensah2@grel.test", dept, site, "Clerk", type: "Senior Staff"));
        Assert.Empty(after.Skipped);
        Assert.Equal(2, after.Added);
        var ekow = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-400"));
        Assert.Equal((EmploymentType.Permanent, 2), (ekow.EmploymentType, ekow.SiteId));

        // Staff already in GRSMS keep their employment type.
        await ImportAsync(Person("DH-402", "Kojo", "Mensah", "k.mensah@grel.test", dept, site, "Clerk", type: "Temporary"));
        var again = await ImportAsync(Person("DH-402", "Kojo", "Mensah", "k.mensah@grel.test", dept, site, "Clerk", type: "Junior"));
        Assert.Equal(1, again.Unchanged);
        Assert.Equal(EmploymentType.Temporary, (await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-402"))).EmploymentType);
    }

    [Fact]
    public void The_API_answer_is_read_as_records_whatever_the_field_case_and_value_type()
    {
        var (records, error) = EmployeeApiService.ToRecords(
            "{\"success\":true,\"data\":[{\"EmployeeId\":1023,\"fullName\":\" Ama Mensah \",\"isManager\":true,\"dateExited\":null}]}", 10);
        Assert.Null(error);
        var r = Assert.Single(records);
        Assert.Equal(("1023", "Ama Mensah", "true", ""), (r["employeeId"], r["FULLNAME"], r["isManager"], r["dateExited"]));
        Assert.Contains("at most 0", EmployeeApiService.ToRecords("[{\"a\":1}]", 0).Error);
        Assert.Equal("1023", ApiEmployee.From(r).StaffNumber);
    }
}
