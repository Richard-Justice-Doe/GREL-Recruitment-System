using System.Globalization;
using Grsms.Application.Common;
using Grsms.Application.Common.Interfaces;
using Grsms.Application.Employees;
using Grsms.Domain.Employees;
using Grsms.Domain.Leave;
using Grsms.Domain.Security;
using Grsms.Domain.Settings;
using static Grsms.Application.Common.Text;

namespace Grsms.Application.Leave;

/// <summary>
/// Phase 30 (docs/45): the Leave setup page ("Set up leave"): the leave types, the annual leave days per grade and GREL's public
/// holidays. Changing a type's days changes balances created from now on; balances already opened keep their entitlement
/// (HR adjusts them when needed).
/// </summary>
public class LeaveSetupService(
    IRepository<LeaveType> types,
    IRepository<LeaveGradeEntitlement> gradeDays,
    IRepository<PublicHoliday> holidays,
    IRepository<Grade> grades,
    IUnitOfWork unitOfWork,
    ICurrentUserService me,
    Settings.ISettingsStore settings)
{
    private static readonly CultureInfo Gb = CultureInfo.GetCultureInfo("en-GB");

    public bool MaySetUp => settings.GetBool(SettingCatalogue.LeaveModule) && me.HasPermission(Permissions.SetUpLeave);

    public async Task<LeaveSetupDto?> GetAsync(int? year, CancellationToken ct = default)
    {
        if (!MaySetUp) return null;
        var y = year ?? DateTime.UtcNow.Year;
        var all = (await types.ListAsync(ct: ct)).OrderBy(t => t.SortOrder).ThenBy(t => t.Name).ToList();
        var byGrade = all.FirstOrDefault(t => t.DaysByGrade && t.IsActive);
        var set = byGrade is null ? [] : (await gradeDays.ListAsync(g => g.LeaveTypeId == byGrade.Id, ct)).ToDictionary(g => g.GradeId, g => g.Days);
        var gradeRows = (await grades.ListAsync(g => g.IsActive, ct)).OrderBy(g => g.SortOrder).ThenBy(g => g.Code)
            .Select(g => (g.Id, GradeService.Label(g), set.TryGetValue(g.Id, out var d) ? d : (decimal?)null)).ToList();
        var from = new DateOnly(y, 1, 1);
        var to = new DateOnly(y, 12, 31);
        var hol = (await holidays.ListAsync(h => h.Date >= from && h.Date <= to, ct)).OrderBy(h => h.Date).Select(h => (h.Id, h.Date, h.Name)).ToList();
        return new LeaveSetupDto(all.Select(ToForm).ToList(), gradeRows, byGrade?.Id, byGrade?.Name, hol, y);
    }

    private static LeaveTypeForm ToForm(LeaveType t) => new()
    {
        Id = t.Id, Code = t.Code, Name = t.Name, DaysPerYear = t.DaysPerYear, HasBalance = t.HasBalance, DaysByGrade = t.DaysByGrade, Paid = t.Paid,
        MaxCarryForwardDays = t.MaxCarryForwardDays, DocumentAfterDays = t.DocumentAfterDays, IsActive = t.IsActive
    };

    public async Task<Result> SaveTypeAsync(LeaveTypeForm form, CancellationToken ct = default)
    {
        if (!MaySetUp) return Result.Failure("Only the HR Manager sets up leave.");
        var code = Clean(form.Code)?.ToUpperInvariant();
        var name = Clean(form.Name);
        var errors = new List<string>();
        if (code is null || code.Length > 20 || !code.All(c => char.IsLetterOrDigit(c) || c == '_')) errors.Add("Enter a short code (letters and digits, e.g. ANNUAL).");
        if (name is null || name.Length > 100) errors.Add("Enter the name (100 characters at most).");
        if (form.DaysPerYear is < 0 or > 366) errors.Add("Days per year must be between 0 and 366.");
        if (form.MaxCarryForwardDays is < 0 or > 366) errors.Add("Carry forward must be between 0 and 366 days.");
        if (form.DocumentAfterDays is < 0 or > 366) errors.Add("Document needed after must be between 0 and 366 days, or empty.");
        if (form.HasBalance && !form.DaysByGrade && form.DaysPerYear == 0) errors.Add("A type limited by a balance needs its days per year.");
        var all = await types.ListAsync(ct: ct);
        if (code is not null && all.Any(t => t.Code == code && t.Id != form.Id)) errors.Add($"The code {code} is already used.");
        if (form.DaysByGrade && all.Any(t => t.DaysByGrade && t.IsActive && t.Id != form.Id)) errors.Add("Only one type can take its days from the grade (annual leave).");
        if (errors.Count > 0) return Result.Failure([.. errors]);

        var t = form.Id is { } id ? await types.GetByIdAsync(id, ct) : null;
        if (form.Id is not null && t is null) return Result.Failure("Leave type not found.");
        if (t is null)
        {
            t = new LeaveType { SortOrder = all.Count == 0 ? 1 : all.Max(x => x.SortOrder) + 1 };
            types.Add(t);
        }
        (t.Code, t.Name, t.DaysPerYear, t.HasBalance, t.DaysByGrade, t.Paid, t.MaxCarryForwardDays, t.DocumentAfterDays, t.IsActive) =
            (code!, name!, form.DaysPerYear, form.HasBalance, form.HasBalance && form.DaysByGrade, form.Paid, form.HasBalance ? form.MaxCarryForwardDays : 0,
             form.DocumentAfterDays, form.IsActive);
        t.Version = Guid.NewGuid();
        return await unitOfWork.TrySaveAsync("Someone else changed this leave type. Please reload the page.", ct);
    }

    /// <summary>Saves the days per grade of the "days by grade" type (empty = the type's own days for that grade).</summary>
    public async Task<Result> SaveGradeDaysAsync(int typeId, IReadOnlyDictionary<int, decimal?> days, CancellationToken ct = default)
    {
        if (!MaySetUp) return Result.Failure("Only the HR Manager sets up leave.");
        if (await types.GetByIdAsync(typeId, ct) is not { DaysByGrade: true }) return Result.Failure("This leave type does not take its days from the grade.");
        if (days.Values.Any(d => d is < 0 or > 366)) return Result.Failure("Days must be between 0 and 366.");
        var existing = (await gradeDays.ListAsync(g => g.LeaveTypeId == typeId, ct)).ToDictionary(g => g.GradeId);
        foreach (var (gradeId, d) in days)
        {
            if (existing.TryGetValue(gradeId, out var row))
            {
                if (d is { } v) row.Days = v;
                else gradeDays.Remove(row);
            }
            else if (d is { } v) gradeDays.Add(new LeaveGradeEntitlement { LeaveTypeId = typeId, GradeId = gradeId, Days = v });
        }
        return await unitOfWork.TrySaveAsync("Someone else changed the days per grade. Please reload the page.", ct);
    }

    public async Task<Result> AddHolidayAsync(DateOnly? date, string? name, CancellationToken ct = default)
    {
        if (!MaySetUp) return Result.Failure("Only the HR Manager sets up leave.");
        name = Clean(name);
        if (date is not { } d) return Result.Failure("Enter the date.");
        if (name is null || name.Length > 100) return Result.Failure("Enter the name of the holiday (100 characters at most).");
        if (await holidays.AnyAsync(h => h.Date == d, ct)) return Result.Failure($"{d.ToString("d MMM yyyy", Gb)} is already a public holiday.");
        holidays.Add(new PublicHoliday { Date = d, Name = name });
        return await unitOfWork.TrySaveAsync("Please try again.", ct);
    }

    public async Task<Result> RemoveHolidayAsync(int id, CancellationToken ct = default)
    {
        if (!MaySetUp) return Result.Failure("Only the HR Manager sets up leave.");
        if (await holidays.GetByIdAsync(id, ct) is not { } h) return Result.Failure("Holiday not found.");
        holidays.Remove(h);
        return await unitOfWork.TrySaveAsync("Please try again.", ct);
    }
}
