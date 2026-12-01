using Grsms.Application.Employees;
using Grsms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Grsms.Web.Controllers;

/// <summary>
/// 30 November 2026 (docs/42): <i>My team</i>, for anyone who manages people (Heads of Department and line managers).
/// Who is on the team is worked out by <see cref="TeamService"/> from the records; someone with no team is refused.
/// </summary>
[Authorize(Policy = Policies.TeamPages)] // 1 Dec 2026: only once the Super Admin switches My team on
public class TeamController(TeamService team) : AppController
{
    public async Task<IActionResult> Index(string? scope, CancellationToken ct)
    {
        var model = await team.GetAsync(scope, DateOnly.FromDateTime(DateTime.UtcNow), ct);
        return model is null ? Forbid() : View(model);
    }
}
