using System.Net;
using Grsms.Application.Settings;
using Grsms.Domain.Security;
using Grsms.Domain.Settings;
using Grsms.Infrastructure.Identity;
using Grsms.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// 30 Nov 2026 (UI clean-up): GREL does not use Policies &amp; procedures or the Executive dashboard, so both are switched off
/// (System settings → Modules in use): hidden from the menu and Administration, and their pages refuse. Switching them back on
/// brings everything back.
/// </summary>
public class ModuleSwitchWebTests(GrsmsWebFactory factory) : IClassFixture<GrsmsWebFactory>
{
    private const string Password = "Test#Pass2026";

    private async Task SwitchAsync(bool on)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsStore>().SaveAsync(new Dictionary<string, string?>
        {
            [SettingCatalogue.KnowledgeModule] = on ? "true" : "false",
            [SettingCatalogue.ExecutiveModule] = on ? "true" : "false",
            [SettingCatalogue.MovementsModule] = on ? "true" : "false",
            [SettingCatalogue.MyTeamModule] = on ? "true" : "false",
            [SettingCatalogue.SeparationsModule] = on ? "true" : "false",
            [SettingCatalogue.LeaveModule] = on ? "true" : "false"
        });
    }

    private async Task<HttpClient> HrManagerAsync()
    {
        const string email = "mod.hrm@grel.test";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByEmailAsync(email) is null)
            {
                var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = "Module Tester", CreatedAt = DateTime.UtcNow };
                Assert.True((await users.CreateAsync(user, Password)).Succeeded);
                await users.AddToRolesAsync(user, [Roles.HrManager]);
            }
        }
        var client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.SignInAsync(email, Password)).StatusCode);
        return client;
    }

    [Fact]
    public async Task Switched_off_modules_disappear_and_refuse_and_come_back_when_switched_on()
    {
        await SwitchAsync(on: false);
        var hrm = await HrManagerAsync();

        var home = await hrm.GetStringAsync("/");
        Assert.DoesNotContain("href=\"/Knowledge\"", home);
        Assert.DoesNotContain("href=\"/Executive\"", home);
        Assert.DoesNotContain("href=\"/Movements\"", home); // 1 Dec 2026: new functions wait for the Super Admin
        Assert.DoesNotContain("Knowledge base", await hrm.GetStringAsync("/Administration"));
        Assert.DoesNotContain("href=\"/Separations\"", home);
        foreach (var path in new[] { "/Knowledge", "/Executive", "/KnowledgeAdmin", "/Movements", "/Team", "/Separations", "/Leave/Mine", "/Leave", "/LeaveSetup" })
            Assert.Contains("/Account/AccessDenied", (await hrm.GetAsync(path)).Headers.Location!.ToString());
        // The switches are on the System settings page (Super Admin), off by default. The one exception: Background checks, an existing
        // function GREL already uses (1 Dec 2026), which stays on until the Super Admin turns it off.
        Assert.All(SettingCatalogue.All.Where(s => s.Group == SettingCatalogue.ModulesGroup && s.Key != SettingCatalogue.BackgroundChecksModule),
            s => Assert.Equal("false", s.Default));
        Assert.Equal("true", SettingCatalogue.Find(SettingCatalogue.BackgroundChecksModule)!.Default);

        await SwitchAsync(on: true);
        home = await hrm.GetStringAsync("/");
        Assert.Contains("href=\"/Knowledge\"", home);
        Assert.Contains("href=\"/Executive\"", home);
        Assert.Contains("href=\"/Movements\"", home);
        Assert.Equal(HttpStatusCode.OK, (await hrm.GetAsync("/Movements")).StatusCode);
        Assert.Contains("href=\"/Separations\"", home);
        Assert.Equal(HttpStatusCode.OK, (await hrm.GetAsync("/Separations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await hrm.GetAsync("/Knowledge")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await hrm.GetAsync("/Executive")).StatusCode);
    }
}
