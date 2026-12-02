using Grsms.Application.Common.Interfaces;
using Grsms.Domain.Employees;
using Grsms.Domain.Leave;

namespace Grsms.Application.Leave;

/// <summary>
/// Trust pass (1 Dec 2026, docs/46 §3.3, GREL's decision): the days a leave type gives an employee in a year, PRO RATA when their
/// grade changed during the year (types set to "days by grade", i.e. annual leave).
///   * A balance opened after the change is worked out from the job history (<see cref="LeaveWorkflow.ProRata"/>).
///   * A balance already open when the grade changes (a movement taking effect, or HR changing the job details) is adjusted at once:
///     the rest of the year from the change counts at the new grade's days (<see cref="OnGradeChangedAsync"/>). The days of the
///     grades are those of Leave setup at that moment; earlier days are not recalculated.
/// </summary>
public class LeaveEntitlements(
    IRepository<LeaveType> types,
    IRepository<LeaveGradeEntitlement> gradeDays,
    IRepository<LeaveBalance> balances,
    IRepository<EmployeeAssignment> assignments)
{
    /// <summary>Days per year of each grade for a type ("days by grade"); grades not listed get the type's own days.</summary>
    public async Task<IReadOnlyDictionary<int, decimal>> GradeDaysAsync(LeaveType t, CancellationToken ct = default) =>
        t.DaysByGrade ? (await gradeDays.ListAsync(x => x.LeaveTypeId == t.Id, ct)).ToDictionary(x => x.GradeId, x => x.Days) : new Dictionary<int, decimal>();

    /// <summary>The days of a year from the employee's job history lines (for many employees at once: the caller loads the lines).</summary>
    public static decimal Entitled(LeaveType t, Employee e, int year, IEnumerable<EmployeeAssignment> lines, IReadOnlyDictionary<int, decimal> byGrade)
    {
        decimal Days(int? grade) => grade is { } g && byGrade.TryGetValue(g, out var d) ? d : t.DaysPerYear;
        if (!t.DaysByGrade) return t.DaysPerYear;
        var history = lines.Select(a => (a.EffectiveFrom, Days(a.GradeId))).ToList();
        return history.Count == 0 ? Days(e.GradeId) : LeaveWorkflow.ProRata(year, history);
    }

    public async Task<decimal> EntitledAsync(LeaveType t, Employee e, int year, CancellationToken ct = default)
    {
        if (!t.DaysByGrade) return t.DaysPerYear;
        var last = new DateOnly(year, 12, 31);
        var lines = await assignments.ListAsync(a => a.EmployeeId == e.Id && a.EffectiveFrom <= last, ct);
        return Entitled(t, e, year, lines, await GradeDaysAsync(t, ct));
    }

    /// <summary>
    /// The employee's grade changes from <paramref name="from"/>: every open balance of a "days by grade" type for that year or
    /// later is adjusted (not saved: the caller saves with the job change). Nothing happens when the days are the same.
    /// </summary>
    public async Task OnGradeChangedAsync(int employeeId, int? oldGrade, int? newGrade, DateOnly from, string byName, CancellationToken ct = default)
    {
        if (oldGrade == newGrade) return;
        foreach (var t in await types.ListAsync(x => x.DaysByGrade && x.HasBalance, ct))
        {
            var byGrade = await GradeDaysAsync(t, ct);
            decimal Days(int? grade) => grade is { } g && byGrade.TryGetValue(g, out var d) ? d : t.DaysPerYear;
            var perYear = Days(newGrade) - Days(oldGrade);
            if (perYear == 0) continue;
            foreach (var b in await balances.ListAsync(x => x.EmployeeId == employeeId && x.LeaveTypeId == t.Id && x.Year >= from.Year, ct))
            {
                var change = LeaveWorkflow.HalfDays(perYear * LeaveWorkflow.ShareFrom(b.Year, from));
                if (change == 0) continue;
                b.Entitled += change;
                var note = $"{(change > 0 ? "+" : "")}{change:0.#} entitled: grade changed on {from.ToString("d MMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-GB"))}, pro rata ({byName})";
                b.AdjustmentNote = b.AdjustmentNote is null ? note : $"{note} | {b.AdjustmentNote}";
                if (b.AdjustmentNote.Length > 1000) b.AdjustmentNote = b.AdjustmentNote[..997] + "...";
                b.Version = Guid.NewGuid();
            }
        }
    }
}
