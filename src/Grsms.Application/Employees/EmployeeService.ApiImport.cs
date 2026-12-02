using System.Globalization;
using Grsms.Domain.Employees;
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
        return new(F("employeeId", "staffNumber", "staffNo", "employeeNumber", "staffId"), full, F("email", "workEmail", "officialEmail", "hrEmail"),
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

    private const string ApiNote = "Updated from the Employee API (Data Hub).";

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

        var deptList = await departments.ListAsync(d => d.IsActive, ct);
        var siteList = await sites.ListAsync(s => s.IsActive, ct);
        var defaultSiteName = settingsStore.Get(SettingCatalogue.EmployeeApiDefaultSite)?.Trim() ?? "";
        var defaultSite = defaultSiteName.Length == 0 ? null : FindPlace(siteList, defaultSiteName, defaultSiteName, s => s.Name, s => s.Code);
        var people = records.Select(ApiEmployee.From).ToList();

        var (added, updated, unchanged) = (0, 0, 0);
        var skipped = new List<string>();
        var notes = new List<string>();
        var seenNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var managerLater = new List<(int EmployeeId, string Manager)>(); // new people whose manager is also new in this import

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
                problems.Add($"no active department '{(p.Department.Length > 0 ? p.Department : p.DepartmentCode)}' in GRSMS (add it, or give the GRSMS department that name)");
            if (site is null && p.Site.Length + p.SiteCode.Length > 0)
                problems.Add($"no active site '{(p.Site.Length > 0 ? p.Site : p.SiteCode)}' in GRSMS (add it, or give the GRSMS site that name)");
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
                    if (defaultSite is not null) site = defaultSite;
                    else problems.Add(defaultSiteName.Length > 0
                        ? $"no site, and the default site '{defaultSiteName}' (Employee API page) is not an active site in GRSMS"
                        : "no site (or set a default site on the Employee API page)");
                }
                if (p.Position.Length == 0) problems.Add("no jobTitle");
                if (p.Email.Length == 0) problems.Add("no email (GRSMS needs one for the account)");
                else if (!seenEmails.Add(p.Email)) problems.Add($"{p.Email} is also the email of someone earlier in the list");

                var form = new RegisterEmployeeForm
                {
                    EmployeeNumber = number, FullName = p.FullName, Email = p.Email, PositionTitle = p.Position, DepartmentId = dept?.Id, SiteId = site?.Id,
                    EmploymentType = type ?? EmploymentType.Permanent, HireDate = hired,
                    Status = ProbationStatuses.Contains(status) ? EmployeeStatus.OnProbation : EmployeeStatus.Active, ReportsToUserId = managerId
                };
                Normalize(form);
                if (problems.Count == 0) problems.AddRange((await ValidateRegistrationAsync(form, ct)).Select(Lower));
                if (problems.Count > 0) { Skip(string.Join("; ", problems.Distinct())); continue; }

                var result = await RegisterValidAsync(form, ct, "Added from the Employee API (Data Hub).");
                if (!result.Succeeded) { Skip(Lower(string.Join(" ", result.Errors))); continue; }
                added++;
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

            var changed = await ApplyJobChangeAsync(existing, open, position, deptId, siteId, existing.GradeId, reportsTo, newType, existing.ContractEndDate, Today, ApiNote, ct);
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
            "fixedterm" or "fixedtermcontract" or "contractstaff" or "contractual" => EmploymentType.FixedTermContract,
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
