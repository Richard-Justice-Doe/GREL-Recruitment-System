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
        string managerN1 = "", string type = "Permanent", string status = "Active", string hired = "2019-03-01T00:00:00", string exited = "", string siteId = "") =>
        new()
        {
            ["employeeId"] = id, ["firstName"] = first, ["lastName"] = last, ["fullName"] = $"{first} {last}", ["departmentId"] = "", ["departmentName"] = dept,
            ["siteId"] = siteId, ["siteName"] = site, ["jobTitle"] = job, ["employmentType"] = type, ["employmentStatus"] = status, ["dateEmployed"] = hired,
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
        Assert.Equal((3, 0, 0), (result.Added, result.Updated, result.Unchanged));
        Assert.Equal(3, result.Skipped.Count);
        Assert.Contains(result.Skipped, s => s.StartsWith("Yaw Boateng (DH-102)") && s.Contains("no active department 'No Such Department'"));
        Assert.Contains(result.Skipped, s => s.StartsWith("Efua Asante (DH-103)") && s.Contains("has left GREL"));
        Assert.Contains(result.Skipped, s => s.Contains("appears twice"));
        // No email: added by the employeeId with a placeholder address, and listed for HR.
        Assert.Contains(result.Notes, s => s.StartsWith("Abena Ofori (DH-104) was added without an email"));
        var abena = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-104"));
        Assert.Equal("dh-104@no-email.grsms.invalid", await Db(db => db.Users.Where(u => u.Id == abena.UserId).Select(u => u.Email).SingleAsync()));

        var ama = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-100"));
        var kofi = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-101"));
        Assert.Equal((EmploymentType.FixedTermContract, EmployeeStatus.OnProbation, new DateOnly(2019, 3, 1), Apm, 2),
            (ama.EmploymentType, ama.Status, ama.HireDate, ama.DepartmentId, ama.SiteId));
        Assert.Equal(kofi.UserId, ama.ReportsToUserId); // the manager came later in the same list
        Assert.Equal("Ama Mensah", await Db(db => db.Users.Where(u => u.Id == ama.UserId).Select(u => u.FullName).SingleAsync()));
        Assert.Equal(mailsBefore, _db.SentEmails().Count); // no email to anyone

        // They are in the Employees list.
        using var scope = _db.NewScope();
        Assert.Equal(3, (await scope.ServiceProvider.GetRequiredService<EmployeeService>().SearchAsync(new EmployeeFilter())).TotalCount);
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
            Person("DH-401", "Adjoa", "Mensah", "a.mensah2@grel.test", dept, site, "Clerk", type: "Senior Staff"),
            Person("DH-403", "Kwesi", "Mensah", "k.mensah3@grel.test", dept, site, "Clerk", type: "FT Contract"));
        Assert.Empty(after.Skipped);
        Assert.Equal(3, after.Added);
        Assert.Equal(EmploymentType.FixedTermContract, (await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-403"))).EmploymentType);
        var ekow = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-400"));
        Assert.Equal((EmploymentType.Permanent, 2), (ekow.EmploymentType, ekow.SiteId));

        // Staff already in GRSMS keep their employment type.
        await ImportAsync(Person("DH-402", "Kojo", "Mensah", "k.mensah@grel.test", dept, site, "Clerk", type: "Temporary"));
        var again = await ImportAsync(Person("DH-402", "Kojo", "Mensah", "k.mensah@grel.test", dept, site, "Clerk", type: "Junior"));
        Assert.Equal(1, again.Unchanged);
        Assert.Equal(EmploymentType.Temporary, (await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-402"))).EmploymentType);
    }

    [Fact]
    public async Task People_sharing_an_email_are_all_added_by_their_employeeId_and_never_emailed_at_the_placeholder()
    {
        AsHrManager();
        var (dept, _, site) = await NamesAsync();
        var mailsBefore = _db.SentEmails().Count;

        var result = await ImportAsync(Person("DH-500", "Ama", "Boakye", "shared@grel.test", dept, site, "Clerk"),
            Person("DH-501", "Kofi", "Boakye", "shared@grel.test", dept, site, "Clerk"),
            Person("DH-502", "Esi", "Boakye", "SHARED@grel.test", dept, site, "Clerk"));

        Assert.Empty(result.Skipped);
        Assert.Equal(3, result.Added);
        Assert.Equal(2, result.Notes.Count(n => n.Contains("shared with someone earlier")));
        var emails = await Db(db => db.Users.Where(u => u.StaffNumber!.StartsWith("DH-50")).OrderBy(u => u.StaffNumber).Select(u => u.Email).ToListAsync());
        Assert.Equal(["shared@grel.test", "dh-501@no-email.grsms.invalid", "dh-502@no-email.grsms.invalid"], emails);

        using var scope = _db.NewScope();
        await scope.ServiceProvider.GetRequiredService<Grsms.Application.Common.Interfaces.IEmailService>()
            .SendAsync("dh-501@no-email.grsms.invalid", "Test", "<p>Test</p>");
        Assert.Equal(mailsBefore, _db.SentEmails().Count);
    }

    [Fact]
    public async Task Missing_departments_are_created_only_when_the_switch_is_on()
    {
        AsHrManager();
        var (_, _, site) = await NamesAsync();

        var off = await ImportAsync(Person("DH-600", "Yaw", "Ansah", "y.ansah@grel.test", "TBU Factory", site, "Operator"));
        Assert.Contains("no active department 'TBU Factory'", Assert.Single(off.Skipped));

        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<ISettingsStore>().SaveAsync(new Dictionary<string, string?> { [SettingCatalogue.ImportCreatesDepartmentsModule] = "true" });
        var on = await ImportAsync(Person("DH-600", "Yaw", "Ansah", "y.ansah@grel.test", "TBU Factory", site, "Operator"),
            Person("DH-601", "Ama", "Ansah", "a.ansah@grel.test", "TBU Factory", site, "Operator"));
        Assert.Equal(2, on.Added);
        Assert.Contains("Department 'TBU Factory' (code TBUFACTORY) was created", Assert.Single(on.Notes)); // once, not per person
        var dept = await Db(db => db.Departments.SingleAsync(d => d.Name == "TBU Factory"));
        Assert.Equal("Operations", await Db(db => db.Divisions.Where(d => d.Id == dept.DivisionId).Select(d => d.Name).SingleAsync()));
        Assert.Equal(dept.Id, (await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-600"))).DepartmentId);

        // A missing site is created the same way (code = siteId).
        var withSite = await ImportAsync(Person("DH-602", "Kojo", "Ansah", "k.ansah@grel.test", "TBU Factory", "Twifo Estate", "Operator", siteId: "twf"));
        Assert.Equal(1, withSite.Added);
        Assert.Contains("Site 'Twifo Estate' (code TWF) was created", Assert.Single(withSite.Notes));
        var twifo = await Db(db => db.Sites.SingleAsync(s => s.Name == "Twifo Estate"));
        Assert.Equal(twifo.Id, (await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-602"))).SiteId);
    }

    [Fact]
    public async Task With_the_switch_on_and_no_default_site_everyone_without_a_site_goes_to_Site_not_set()
    {
        AsHrManager();
        var (dept, _, _) = await NamesAsync();
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<ISettingsStore>().SaveAsync(new Dictionary<string, string?> { [SettingCatalogue.ImportCreatesDepartmentsModule] = "true" });

        var result = await ImportAsync(Person("DH-700", "Ekua", "Arhin", "e.arhin@grel.test", dept, "", "Clerk"),
            Person("DH-701", "Kobina", "Arhin", "k.arhin@grel.test", dept, "", "Clerk"));
        Assert.Empty(result.Skipped);
        Assert.Equal(2, result.Added);
        Assert.Contains(EmployeeService.UnsetSiteName, Assert.Single(result.Notes)); // created once, not per person
        var unset = await Db(db => db.Sites.SingleAsync(s => s.Name == EmployeeService.UnsetSiteName));
        Assert.All(await Db(db => db.Employees.Where(e => e.EmployeeNumber.StartsWith("DH-70")).ToListAsync()), e => Assert.Equal(unset.Id, e.SiteId));

        // The next import reuses it.
        var again = await ImportAsync(Person("DH-702", "Esi", "Arhin", "es.arhin@grel.test", dept, "", "Clerk"));
        Assert.Equal(1, again.Added);
        Assert.Empty(again.Notes);
        Assert.Equal(1, await Db(db => db.Sites.CountAsync(s => s.Name == EmployeeService.UnsetSiteName)));
    }

    [Fact]
    public async Task A_Data_Hub_file_on_Employees_Import_follows_the_API_rules()
    {
        AsHrManager();
        var (dept, _, site) = await NamesAsync();
        var csv = string.Join(",", EmployeeService.DataHubColumns) + "\r\n" +
                  $"DH-700,Kofi,Annan,Kofi Annan,,{dept},,{site},Clerk,Junior,Active,2020-01-15,,,M,hr@grel.test,,,false,\r\n" +
                  $"DH-701,Esi,Annan,Esi Annan,,No Such Department,,{site},Clerk,Permanent,Active,2020-01-15,,,F,,,,false,e.annan@grel.test\r\n";
        using var scope = _db.NewScope();
        var result = await scope.ServiceProvider.GetRequiredService<EmployeeService>()
            .ImportAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)));

        Assert.False(result.Succeeded); // the page shows the summary
        Assert.NotNull(result.DataHub);
        Assert.Equal(1, result.DataHub!.Added);
        Assert.Contains("Esi Annan (DH-701)", Assert.Single(result.DataHub.Skipped));
        var kofi = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "DH-700"));
        Assert.Equal(EmploymentType.Permanent, kofi.EmploymentType);
        Assert.Equal("dh-700@no-email.grsms.invalid", await Db(db => db.Users.Where(u => u.Id == kofi.UserId).Select(u => u.Email).SingleAsync())); // not hrEmail
    }

    /// <summary>A minimal .xlsx as Excel writes it: shared strings, a number, a date-formatted cell and an empty column left out.</summary>
    private static MemoryStream Workbook(string sheetXml, string sharedXml)
    {
        var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open());
                w.Write(xml);
            }
            const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Part("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Staff\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\" Type=\"x\"/></Relationships>");
            Part("xl/styles.xml", $"<styleSheet xmlns=\"{main}\"><cellXfs count=\"2\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/></cellXfs></styleSheet>");
            Part("xl/sharedStrings.xml", $"<sst xmlns=\"{main}\">{sharedXml}</sst>");
            Part("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{main}\"><sheetData>{sheetXml}</sheetData></worksheet>");
        }
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public async Task An_Excel_workbook_is_imported_like_the_CSV_file()
    {
        AsHrManager();
        var (dept, _, site) = await NamesAsync();
        string[] strings = ["employeeId", "fullName", "departmentName", "siteName", "jobTitle", "dateEmployed", "email", "Kofi Annan", dept, site, "Clerk", "k.annan@grel.test"];
        var shared = string.Concat(strings.Select(s => $"<si><t>{System.Security.SecurityElement.Escape(s)}</t></si>"));
        string S(string cell, int i) => $"<c r=\"{cell}\" t=\"s\"><v>{i}</v></c>";
        // Row 2: the staff number is a number, the date is an Excel date (43845 = 2020-01-15), column H (email) after an empty G.
        var sheet = $"<row r=\"1\">{S("A1", 0)}{S("B1", 1)}{S("C1", 2)}{S("D1", 3)}{S("E1", 4)}{S("F1", 5)}{S("H1", 6)}</row>" +
                    $"<row r=\"2\"><c r=\"A2\"><v>10000001</v></c>{S("B2", 7)}{S("C2", 8)}{S("D2", 9)}{S("E2", 10)}<c r=\"F2\" s=\"1\"><v>43845</v></c>{S("H2", 11)}</row>";

        var rows = Grsms.Application.Common.XlsxReader.ReadFirstSheet(Workbook(sheet, shared));
        Assert.Equal(["10000001", "Kofi Annan", dept, site, "Clerk", "2020-01-15", "", "k.annan@grel.test"], rows[1]);

        using var scope = _db.NewScope();
        var result = await scope.ServiceProvider.GetRequiredService<EmployeeService>().ImportExcelAsync(Workbook(sheet, shared));
        Assert.Equal(1, result.DataHub!.Added);
        var kofi = await Db(db => db.Employees.SingleAsync(e => e.EmployeeNumber == "10000001"));
        Assert.Equal(new DateOnly(2020, 1, 15), kofi.HireDate);

        // Not a workbook: a clear message, nothing imported.
        var junk = await scope.ServiceProvider.GetRequiredService<EmployeeService>().ImportExcelAsync(new MemoryStream("not a zip"u8.ToArray()));
        Assert.Contains("not an Excel workbook", Assert.Single(junk.Errors));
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
