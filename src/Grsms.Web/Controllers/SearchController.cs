using Grsms.Application.Applications;
using Grsms.Application.Employees;
using Grsms.Application.Recruitment;
using Grsms.Application.Vacancies;
using Grsms.Web.Helpers;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Grsms.Web.Controllers;

/// <summary>
/// UI clean-up batch 2 (30 Nov 2026): one search box for staff (top bar), looking in requests, vacancies, candidates and
/// employees at once. Each section is shown only to people who may open that list, and each is searched through the list's
/// own service, so the same row scoping applies (an HOD finds only their departments' records, and so on).
/// </summary>
[Authorize(Policy = Policies.Staff)]
public class SearchController(IAuthorizationService auth) : AppController
{
    /// <summary>Rows shown per section; "See all" opens the list with the same search.</summary>
    public const int PerSection = 5;

    public async Task<IActionResult> Index(string? q,
        [FromServices] RecruitmentRequestService requests, [FromServices] VacancyService vacancies,
        [FromServices] ApplicationService applications, [FromServices] EmployeeService employees, CancellationToken ct)
    {
        q = q?.Trim();
        if (q is { Length: > 100 }) q = q[..100];
        var model = new SearchResultsModel(q ?? "");
        if (string.IsNullOrEmpty(q)) return View(model);

        async Task<bool> May(string policy) => (await auth.AuthorizeAsync(User, policy)).Succeeded;

        if (await May(Policies.RecruitmentRequests))
        {
            var r = await requests.SearchAsync(new RecruitmentRequestFilter { Search = q, PageSize = PerSection }, ct);
            model.Sections.Add(new("Recruitment requests", "fa-regular fa-file-lines", r.TotalCount,
                Url.Action("Index", "RecruitmentRequests", new { tab = "all", Search = q })!,
                r.Items.Select(x => new SearchHit(x.RequestNumber, x.PositionTitle, x.DepartmentName, x.Status.DisplayName(),
                    Url.Action("Details", "RecruitmentRequests", new { id = x.Id })!)).ToList()));
        }
        if (await May(Policies.Vacancies))
        {
            var r = await vacancies.SearchAsync(new VacancyFilter { Tab = "all", Search = q, PageSize = PerSection }, ct);
            model.Sections.Add(new("Vacancies", "fa-solid fa-briefcase", r.TotalCount,
                Url.Action("Index", "Vacancies", new { Tab = "all", Search = q })!,
                r.Items.Select(x => new SearchHit(x.VacancyNumber, x.JobTitle, x.DepartmentName, x.Status.DisplayName(),
                    Url.Action("Details", "Vacancies", new { id = x.Id })!)).ToList()));
        }
        if (await May(Policies.Applications))
        {
            var r = await applications.SearchAsync(new ApplicationFilter { Tab = "all", Search = q, PageSize = PerSection }, ct);
            model.Sections.Add(new("Candidates", "fa-solid fa-inbox", r.TotalCount,
                Url.Action("Index", "Applications", new { Tab = "all", Search = q })!,
                r.Items.Select(x => new SearchHit(x.ApplicationNumber, x.FullName, $"{x.JobTitle} ({x.VacancyNumber})", x.Status.DisplayName(),
                    Url.Action("Details", "Applications", new { id = x.Id })!)).ToList()));
        }
        if (await May(Policies.Employees))
        {
            var r = await employees.SearchAsync(new EmployeeFilter { Search = q, PageSize = PerSection }, ct);
            model.Sections.Add(new("Employees", "fa-solid fa-id-card-clip", r.TotalCount,
                Url.Action("Index", "Employees", new { search = q })!,
                r.Items.Select(x => new SearchHit(x.EmployeeNumber, x.Name, $"{x.PositionTitle} · {x.DepartmentName}", x.Status.DisplayName(),
                    Url.Action("Details", "Employees", new { id = x.Id })!)).ToList()));
        }
        return View(model);
    }
}

/// <param name="Query">What was searched for (empty: the page only shows the box).</param>
public sealed record SearchResultsModel(string Query)
{
    public List<SearchSection> Sections { get; } = [];
    public int Total => Sections.Sum(s => s.Total);
}

/// <param name="SeeAllUrl">The section's own list, filtered by the same words.</param>
public sealed record SearchSection(string Title, string Icon, int Total, string SeeAllUrl, IReadOnlyList<SearchHit> Hits);

public sealed record SearchHit(string Number, string Title, string Detail, string Status, string Url);
