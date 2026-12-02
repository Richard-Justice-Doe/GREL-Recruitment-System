using System.Globalization;
using Grsms.Application.Common;
using Grsms.Domain.Employees;
using Grsms.Domain.Organization;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Settings;

namespace Grsms.Application.Employees;

/// <summary>What "Import into Employees" did: counts, and every person left out with the reason.</summary>
/// <param name="Skipped">People not added or changed, one line each with the reason.</param>
/// <param name="Notes">Things HR should look at that GRSMS does not change by itself (e.g. someone who left GREL).</param>
public record EmployeeApiImportResult(int Added, int Updated, int Unchanged, IReadOnlyList<string> Skipped, IReadOnlyList<string> Notes, string? Error = null)
{
    public static EmployeeApiImportResult Failed(string error) => new(0, 0, 0, [], [], error);
}

/// <summary>One person from the Employee API, read from the fields GREL's Data Hub returns (other common names are accepted too).</summary>
public record ApiEmployee(string StaffNumber, string FullName, string Email, string Department, string DepartmentCode, string Site, string SiteCode,
    string Position, string EmploymentType, string Status, string HireDate, string ExitDate, string Manager)
{
    public static ApiEmployee From(IReadOnlyDictionary<string, string> r)
    {
        string F(params string[] names) => names.Select(n => r.GetValueOrDefault(n)?.Trim() ?? "").FirstOrDefault(v => v.Length > 0) ?? "";
        var full = F("fullName", "name", "employeeName");
        if (full.Length == 0) full = $"{F("firstName", "givenName")} {F("lastName", "surname", "familyName")}".Trim();
        return new(F("employeeId", "staffNumber", "staffNo", "employeeNumber", "staffId"), full, F("email", "workEmail", "officialEmail") /* not hrEmail: it may be HR's address, not the person's */,
            F("departmentName", "department"), F("departmentCode", "departmentId"), F("siteName", "site", "location"), F("siteCode", "siteId"),
            F("jobTitle", "position", "positionTitle", "designation"), F("employmentType", "contractType"), F("employmentStatus", "status"),
            F("dateEmployed", "hireDate", "dateJoined", "startDate"), F("dateExited", "exitDate", "dateLeft", "separationDate"),
            F("managerN1", "managerEmployeeId", "managerId", "managerEmail", "manager"));
    }
}

/// <summary>
/// 2 December 2026: Administration → Employee API → "Import into Employees" (Modules in use → "Import employees from the Employee
/// API", off by default). Each person is matched to GRSMS by the staff number (the API's employeeId):
///   * not in GRSMS yet → registered like a CSV import (an account without a password, NO email is sent);
///   * already in GRSMS → position, department, site, employment type and line manager are brought up to date with a new job
///     history line (grade, contract end, name and email are left as GRSMS has them);
///   * left GREL according to the API (a date exited, or a status like "Exited") → never added, and never separated automatically:
///     listed for HR, who record the separation in GRSMS.
/// Unlike the CSV import, a wrong row does not stop the others: it is skipped and listed with the reason, so the import can be run
/// again after fixing it (e.g. adding a missing department). Needs "Manage employees"; nobody changes their own record.
/// </summary>
public partial class EmployeeService
{
    public bool ApiImportIsOn => settingsStore.GetBool(SettingCatalogue.EmployeeApiImportModule);

    /// <summary>The import button is shown and allowed: the module is on and the person may manage employees.</summary>
    public bool MayImportFromApi => ApiImportIsOn && MayManage;

    private const string ApiSource = "the Employee API (Data Hub)";

    /// <summary>2 Dec 2026: the site for people the Data Hub sends without one, when no default site is picked.</summary>
    public const string UnsetSiteName = "Site not set (Data Hub)";
    private const string UnsetSiteCode = "NOSITE";

    /// <summary>2 Dec 2026: Modules in use → "Employee imports create missing departments".</summary>
    public bool ImportCreatesDepartments => settingsStore.GetBool(SettingCatalogue.ImportCreatesDepartmentsModule);

    private static readonly string[] LeftStatuses =
        ["exited", "exit", "left", "separated", "terminated", "resigned", "retired", "dismissed", "deceased", "inactive", "withdrawn", "former"];

    private static readonly string[] ProbationStatuses = ["probation", "onprobation", "probationary"];

    /// <summary>
    /// 2 Dec 2026: the Data Hub sends a staff category (Junior, Senior…) in employmentType rather than a contract type. Such people
    /// count as Permanent when added; staff already in GRSMS keep the employment type they have.
    /// </summary>
    private static readonly string[] StaffCategories =
        ["junior", "juniorstaff", "senior", "seniorstaff", "management", "managementstaff", "seniormanagement", "middlemanagement", "executive"];

    public async Task<EmployeeApiImportResult> ImportFromApiAsync(IReadOnlyList<IReadOnlyDictionary<string, string>> records, CancellationToken ct = default)
    {
        if (!ApiImportIsOn) return EmployeeApiImportResult.Failed("Importing from the Employee API is switched off (System settings → Modules in use).");
        if (!MayManage) return EmployeeApiImportResult.Failed("You may not register or update employees.");
        if (records.Count > MaxImportRows) return EmployeeApiImportResult.Failed($"Import at most {MaxImportRows} employees at a time.");
        return await ImportRecordsAsync(records, ApiSource, ct);
    }

    /// <summary>
    /// The import itself, shared by the Employee API and a Data Hub file uploaded on Employees → Import (2 Dec 2026: both use the
    /// Data Hub's columns). <paramref name="source"/> goes into the job history notes, e.g. "the Employee API (Data Hub)".
    /// </summary>
    private async Task<EmployeeApiImportResult> ImportRecordsAsync(IReadOnlyList<IReadOnlyDictionary<string, string>> records, string source, CancellationToken ct)
    {
        var deptList = (await departments.ListAsync(d => d.IsActive, ct)).ToList();
        var siteList = (await sites.ListAsync(s => s.IsActive, ct)).ToList();
        var defaultSiteName = settingsStore.Get(SettingCatalogue.EmployeeApiDefaultSite)?.Trim() ?? "";
        var defaultSite = defaultSiteName.Length == 0 ? null : FindPlace(siteList, defaultSiteName, defaultSiteName, s => s.Name, s => s.Code);
        var people = records.Select(ApiEmployee.From).ToList();

        var (added, updated, unchanged) = (0, 0, 0);
        var skipped = new List<string>();
        var notes = new List<string>();
        var seenNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var managerLater = new List<(int EmployeeId, string Manager)>(); // new people whose manager is also new in this import
        Site? unsetSite = null;
        string? unsetSiteProblem = null;

        foreach (var p in people)
        {
            var number = p.StaffNumber.Trim().ToUpperInvariant();
            var who = $"{(p.FullName.Length > 0 ? p.FullName : "No name")} ({(number.Length > 0 ? number : "no employeeId")})";
            void Skip(string why) => skipped.Add($"{who}: {why}.");

            if (number.Length == 0) { Skip("no employeeId, so GRSMS cannot match them"); continue; }
            if (!seenNumbers.Add(number)) { Skip("this employeeId appears twice in the list"); continue; }

            var problems = new List<string>();
            var dept = FindPlace(deptList, p.Department, p.DepartmentCode, d => d.Name, d => d.Code);
            var site = FindPlace(siteList, p.Site, p.SiteCode, s => s.Name, s => s.Code);
            if (dept is null && p.Department.Length + p.DepartmentCode.Length > 0)
            {
                if (ImportCreatesDepartments)
                {
                    var (created, problem) = await CreateDepartmentAsync(p.Department, p.DepartmentCode, deptList, ct);
                    if (created is not null)
                    {
                        dept = created;
                        notes.Add($"Department '{created.Name}' (code {created.Code}) was created. Set its Head of Department in Administration → Departments.");
                    }
                    else problems.Add(problem!);
                }
                else problems.Add($"no active department '{(p.Department.Length > 0 ? p.Department : p.DepartmentCode)}' in GRSMS (add it, or give the GRSMS department that name)");
            }
            if (site is null && p.Site.Length + p.SiteCode.Length > 0)
            {
                if (ImportCreatesDepartments) // 2 Dec 2026: the same switch creates missing sites
                {
                    var (created, problem) = await CreateSiteAsync(p.Site, p.SiteCode, siteList, ct);
                    if (created is not null)
                    {
                        site = created;
                        notes.Add($"Site '{created.Name}' (code {created.Code}) was created. Add its type and location in Administration → Sites if needed.");
                    }
                    else problems.Add(problem!);
                }
                else problems.Add($"no active site '{(p.Site.Length > 0 ? p.Site : p.SiteCode)}' in GRSMS (add it, or give the GRSMS site that name)");
            }
            var isCategory = StaffCategories.Contains(p.EmploymentType.Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant());
            EmploymentType? type = p.EmploymentType.Length == 0 || isCategory ? null : ApiEmploymentType(p.EmploymentType);
            if (p.EmploymentType.Length > 0 && !isCategory && type is null) problems.Add($"unknown employment type '{p.EmploymentType}'");
            var status = p.Status.Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
            var hasLeft = p.ExitDate.Length > 0 || LeftStatuses.Contains(status);
            var managerId = await ApiManagerAsync(p.Manager, ct);

            var existing = (await employees.ListAsync(x => x.EmployeeNumber == number, ct)).FirstOrDefault();
            if (existing is null)
            {
                if (hasLeft) { Skip($"has left GREL according to the API ({(p.ExitDate.Length > 0 ? "date exited " + p.ExitDate : p.Status)}), so not added"); continue; }
                var hired = ApiDate(p.HireDate);
                if (p.HireDate.Length == 0) problems.Add("no dateEmployed");
                else if (hired is null) problems.Add($"dateEmployed '{p.HireDate}' is not a date");
                if (p.Department.Length + p.DepartmentCode.Length == 0) problems.Add("no department");
                if (p.Site.Length + p.SiteCode.Length == 0)
                {
                    // 2 Dec 2026: no default site picked, but imports may create places → everyone without a site goes to one
                    // "Site not set (Data Hub)" site (created once), so the whole list is imported in one go; HR moves them later.
                    if (defaultSite is null && defaultSiteName.Length == 0 && ImportCreatesDepartments)
                    {
                        if (unsetSite is null && unsetSiteProblem is null)
                        {
                            unsetSite = FindPlace(siteList, UnsetSiteName, UnsetSiteCode, s => s.Name, s => s.Code);
                            if (unsetSite is null)
                            {
                                (unsetSite, unsetSiteProblem) = await CreateSiteAsync(UnsetSiteName, UnsetSiteCode, siteList, ct);
                                if (unsetSite is not null)
                                    notes.Add($"People the Data Hub sends without a site were put in the site '{UnsetSiteName}'. Move them to their real site " +
                                              "(Employees → filter by that site), or pick a default site on the Employee API page.");
                            }
                        }
                        defaultSite = unsetSite;
                    }
                    if (defaultSite is not null) site = defaultSite;
                    else if (unsetSiteProblem is not null) problems.Add($"no site, and {unsetSiteProblem}");
                    else problems.Add(defaultSiteName.Length > 0
                        ? $"no site, and the default site '{defaultSiteName}' (Employee API page) is not an active site in GRSMS"
                        : "no site (or set a default site on the Employee API page)");
                }
                if (p.Position.Length == 0) problems.Add("no jobTitle");
                // 2 Dec 2026: the employeeId is what matters; not every employee has an email of their own. Without one (or with one
                // already used by someone else) they are added with a placeholder address that never receives mail.
                var email = p.Email;
                string? noEmail = null;
                if (email.Length == 0) noEmail = "no email in the Data Hub";
                else if (!System.Net.Mail.MailAddress.TryCreate(email, out _) || email.Length > 256 || PlaceholderEmail.Is(email)) noEmail = $"'{email}' is not a valid email";
                else if (!seenEmails.Add(email)) noEmail = $"{email} is shared with someone earlier in the list";
                else if (await accounts.FindByEmailAsync(email, ct) is { } owner && (owner.IsCandidate || await employees.AnyAsync(x => x.UserId == owner.Id, ct)))
                    noEmail = $"{email} already belongs to {(owner.IsCandidate ? "a candidate" : owner.FullName)} in GRSMS";
                if (noEmail is not null) email = PlaceholderEmail.For(number);

                var form = new RegisterEmployeeForm
                {
                    EmployeeNumber = number, FullName = p.FullName, Email = email, PositionTitle = p.Position, DepartmentId = dept?.Id, SiteId = site?.Id,
                    EmploymentType = type ?? EmploymentType.Permanent, HireDate = hired,
                    Status = ProbationStatuses.Contains(status) ? EmployeeStatus.OnProbation : EmployeeStatus.Active, ReportsToUserId = managerId
                };
                Normalize(form);
                if (problems.Count == 0) problems.AddRange((await ValidateRegistrationAsync(form, ct)).Select(Lower));
                if (problems.Count > 0) { Skip(string.Join("; ", problems.Distinct())); continue; }

                var result = await RegisterValidAsync(form, ct, $"Added from {source}.");
                if (!result.Succeeded) { Skip(Lower(string.Join(" ", result.Errors))); continue; }
                added++;
                if (noEmail is not null)
                    notes.Add($"{who} was added without an email ({noEmail}). GRSMS sends them nothing and they cannot sign in until " +
                              "their own email is entered in User management.");
                if (managerId is null && p.Manager.Length > 0) managerLater.Add((result.Value, p.Manager));
                continue;
            }

            // Already in GRSMS.
            if (existing.Status == EmployeeStatus.Separated)
            {
                if (hasLeft) unchanged++;
                else Skip("has left GREL according to GRSMS but is current in the API; check the record (rehiring goes through recruitment)");
                continue;
            }
            if (hasLeft)
            {
                notes.Add($"{who} has left GREL according to the API ({(p.ExitDate.Length > 0 ? "date exited " + p.ExitDate : p.Status)}) but is current in GRSMS: " +
                          "record the separation in GRSMS.");
                continue;
            }
            if (problems.Count > 0) { Skip(string.Join("; ", problems)); continue; }

            var position = p.Position.Length > 0 ? Collapse(p.Position) : existing.PositionTitle;
            var (deptId, siteId) = (dept?.Id ?? existing.DepartmentId, site?.Id ?? existing.SiteId);
            var newType = type ?? existing.EmploymentType;
            var reportsTo = managerId is not null && managerId != existing.UserId ? managerId : existing.ReportsToUserId;
            if ((position, deptId, siteId, newType, reportsTo) == (existing.PositionTitle, existing.DepartmentId, existing.SiteId, existing.EmploymentType, existing.ReportsToUserId))
            {
                unchanged++;
                continue;
            }
            if (existing.UserId == me.UserId) { Skip("this is your own record; another member of HR must import the change"); continue; }

            var open = (await assignments.ListAsync(a => a.EmployeeId == existing.Id && a.EffectiveTo == null, ct)).OrderByDescending(a => a.EffectiveFrom).FirstOrDefault();
            var jobErrors = await ValidateJobAsync(position, deptId, siteId, existing.GradeId, reportsTo, newType, existing.ContractEndDate, Today, existing, ct);
            if ((open?.EffectiveFrom ?? existing.HireDate) > Today) jobErrors.Add("their current job details start in the future");
            if (jobErrors.Count > 0) { Skip(string.Join("; ", jobErrors.Select(Lower))); continue; }

            var changed = await ApplyJobChangeAsync(existing, open, position, deptId, siteId, existing.GradeId, reportsTo, newType, existing.ContractEndDate, Today, $"Updated from {source}.", ct);
            if (changed.Succeeded) updated++;
            else Skip(Lower(string.Join(" ", changed.Errors)));
        }

        // Line managers who were themselves added in this import (only for people added now: nothing in history to rewrite).
        foreach (var (employeeId, manager) in managerLater)
        {
            if (await ApiManagerAsync(manager, ct) is not { } managerId || await employees.GetByIdAsync(employeeId, ct) is not { } e || managerId == e.UserId) continue;
            e.ReportsToUserId = managerId;
            foreach (var a in await assignments.ListAsync(a => a.EmployeeId == employeeId && a.EffectiveTo == null, ct)) a.ReportsToUserId = managerId;
        }
        if (managerLater.Count > 0) await unitOfWork.SaveChangesAsync(ct);

        return new(added, updated, unchanged, skipped, notes);
    }

    /// <summary>
    /// 2 Dec 2026: a department the Data Hub names but GRSMS does not have (Modules in use → "Employee imports create missing
    /// departments"). Name = departmentName, code = departmentId (or made from the name), division = the one set on the Employee
    /// API page. An inactive department with that name or code is not reopened: HR decides that.
    /// </summary>
    private async Task<(Department? Created, string? Problem)> CreateDepartmentAsync(string name, string code, List<Department> active, CancellationToken ct)
    {
        name = Collapse(name.Length > 0 ? name : code);
        code = code.Trim().ToUpperInvariant();
        if (name.Length > 150) return (null, $"department name '{name}' is longer than 150 characters");
        var all = await departments.ListAsync(ct: ct);
        bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (all.FirstOrDefault(d => Same(d.Name, name) || (code.Length > 0 && Same(d.Code, code))) is { } inactive)
            return (null, $"department '{inactive.Name}' is inactive in GRSMS (switch it back on in Administration → Departments)");

        var divisionName = settingsStore.Get(SettingCatalogue.EmployeeApiNewDepartmentDivision)?.Trim() ?? "";
        var division = Match(await divisions.ListAsync(d => d.IsActive, ct), divisionName, d => d.Name, d => d.Code);
        if (division is null)
            return (null, $"no department '{name}' in GRSMS, and the division for new departments ('{divisionName}', Employee API page) is not an active division");

        if (code.Length is 0 or > 20) code = MakeCode(name, "DEPT", all.Select(d => d.Code));
        var department = new Department { Name = name, Code = code, DivisionId = division.Id, IsActive = true, Description = "Created by an employee import from the Data Hub." };
        departments.Add(department);
        await unitOfWork.SaveChangesAsync(ct);
        active.Add(department);
        return (department, null);
    }

    /// <summary>
    /// 2 Dec 2026: a site the Data Hub names but GRSMS does not have (same switch as departments). Name = siteName, code = siteId
    /// (or made from the name). An inactive site with that name or code is not reopened.
    /// </summary>
    private async Task<(Site? Created, string? Problem)> CreateSiteAsync(string name, string code, List<Site> active, CancellationToken ct)
    {
        name = Collapse(name.Length > 0 ? name : code);
        code = code.Trim().ToUpperInvariant();
        if (name.Length > 150) return (null, $"site name '{name}' is longer than 150 characters");
        var all = await sites.ListAsync(ct: ct);
        if (all.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                    (code.Length > 0 && string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase))) is { } inactive)
            return (null, $"site '{inactive.Name}' is inactive in GRSMS (switch it back on in Administration → Sites)");
        if (code.Length is 0 or > 20) code = MakeCode(name, "SITE", all.Select(s => s.Code));
        var site = new Site { Name = name, Code = code, IsActive = true };
        sites.Add(site);
        await unitOfWork.SaveChangesAsync(ct);
        active.Add(site);
        return (site, null);
    }

    /// <summary>A code from a name ("TBU Factory" → "TBUFACTORY"), at most 20 characters, not used yet ("-2", "-3"… if it is).</summary>
    private static string MakeCode(string name, string fallback, IEnumerable<string> used)
    {
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var made = new string(name.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        var first = made.Length == 0 ? fallback : made[..Math.Min(made.Length, 16)];
        var code = first;
        for (var i = 2; taken.Contains(code); i++) code = $"{first}-{i}";
        return code;
    }

    /// <summary>
    /// 2 Dec 2026: Employees → Import with a file in the Data Hub's format (a header row with employeeId, fullName, departmentName…,
    /// as the Employee API and its "Export to CSV" give). Same rules as the API import; the module switch for the API is not needed.
    /// </summary>
    private async Task<EmployeeImportResult> ImportDataHubFileAsync(List<string> header, List<string[]> rows, CancellationToken ct)
    {
        var records = rows.Skip(1).Select(r =>
        {
            var record = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Count; i++)
                if (header[i].Length > 0) record.TryAdd(header[i], Cell(r, i));
            return (IReadOnlyDictionary<string, string>)record;
        }).ToList();
        var result = await ImportRecordsAsync(records, "a Data Hub file", ct);
        return new(result.Added + result.Updated, [], result);
    }

    /// <summary>Department or site by name or code (the API's name first, then its id/code).</summary>
    private static T? FindPlace<T>(IReadOnlyList<T> items, string name, string code, Func<T, string> nameOf, Func<T, string> codeOf) where T : class =>
        Match(items, name, nameOf, codeOf) ?? Match(items, code, nameOf, codeOf);

    /// <summary>The line manager's account: the API gives their employeeId (managerN1) or their email; a name alone cannot be matched safely.</summary>
    private async Task<string?> ApiManagerAsync(string manager, CancellationToken ct)
    {
        manager = manager.Trim();
        if (manager.Length == 0) return null;
        if (manager.Contains('@'))
            return await accounts.FindByEmailAsync(manager, ct) is { IsCandidate: false, IsActive: true } byEmail ? byEmail.Id : null;
        var number = manager.ToUpperInvariant();
        return (await employees.ListAsync(x => x.EmployeeNumber == number && x.Status != EmployeeStatus.Separated, ct)).FirstOrDefault()?.UserId;
    }

    /// <summary>The API's employment type in GRSMS terms ("Contract", "Fixed term", "NSS", "Intern"…), or null when unknown.</summary>
    private static EmploymentType? ApiEmploymentType(string text)
    {
        if (TryEnum<EmploymentType>(text, out var exact)) return exact;
        var t = text.Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
        return t switch
        {
            "permanentstaff" or "fulltime" or "fulltimepermanent" or "established" => EmploymentType.Permanent,
            "fixedterm" or "fixedtermcontract" or "contractstaff" or "contractual"
                or "ftcontract" or "ftc" or "ft" or "fixedtermstaff" => EmploymentType.FixedTermContract, // 2 Dec 2026: the Data Hub writes "FT Contract"
            "temp" or "temporarystaff" => EmploymentType.Temporary,
            "daily" or "casualworker" or "casuallabour" => EmploymentType.Casual,
            "intern" or "internship" or "attachment" or "industrialattachment" => EmploymentType.Internship,
            "nss" or "nationalservice" or "nationalservicepersonnel" => EmploymentType.NationalService,
            _ => null
        };
    }

    /// <summary>A date as the API sends it: ISO ("2019-03-01", "2019-03-01T00:00:00Z") or day first ("01/03/2019").</summary>
    private static DateOnly? ApiDate(string text)
    {
        if (text.Length == 0) return null;
        if (DateOnly.TryParseExact(text, ["yyyy-MM-dd", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "d MMM yyyy"], CultureInfo.GetCultureInfo("en-GB"), DateTimeStyles.None, out var d))
            return d;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) && text.Length >= 10 && text[4] == '-')
            return DateOnly.FromDateTime(dt.Date);
        return null;
    }
}
