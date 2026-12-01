using Grsms.Domain.Settings;
using Grsms.Application.Common.Interfaces;
using Grsms.Domain.Security;
using Microsoft.AspNetCore.Authorization;

namespace Grsms.Web.Security;

/// <summary>
/// Named authorization policies. A controller says <c>[Authorize(Policy = Policies.MasterData)]</c>
/// instead of listing role names, so who may do what is decided in ONE place.
///
/// Phase 14: most policies are now a PERMISSION (Domain/Security/Permissions.cs). Which roles hold each permission is
/// set by the Super Admin on the Roles &amp; permissions screen; the defaults reproduce what each role could do before.
/// The full permission matrix is documented in docs/04-security-and-roles.md.
/// </summary>
public static class Policies
{
    /// <summary>Maintain divisions, departments, units and sites.</summary>
    public const string MasterData = nameof(MasterData);

    /// <summary>Create and manage user accounts.</summary>
    public const string UserAdmin = nameof(UserAdmin);

    /// <summary>Read the audit trail.</summary>
    public const string AuditTrail = nameof(AuditTrail);

    /// <summary>Any GREL staff member (every role except Candidate).</summary>
    public const string Staff = nameof(Staff);

    /// <summary>Open the Recruitment Requests screens (which requests each person sees is decided by the service).</summary>
    public const string RecruitmentRequests = nameof(RecruitmentRequests);

    /// <summary>Raise a new recruitment request.</summary>
    public const string RaiseRecruitmentRequest = nameof(RaiseRecruitmentRequest);

    /// <summary>Open the Vacancies screens (what each person may do there is decided by VacancyService).</summary>
    public const string Vacancies = nameof(Vacancies);

    /// <summary>Open the staff Applications screens (which applications each person sees is decided by ApplicationService).</summary>
    public const string Applications = nameof(Applications);

    /// <summary>Open the Job adverts screens (what each person may do there is decided by AdvertService).</summary>
    public const string Adverts = nameof(Adverts);

    /// <summary>11 Nov 2026 (docs/29 change 2): the advert review steps. Rejecting is checked by AdvertService (HR or IT reviewer).</summary>
    public const string ReviewAdvertsHr = nameof(ReviewAdvertsHr);
    public const string PublishAdverts = nameof(PublishAdverts);
    public const string ReturnAdverts = nameof(ReturnAdverts);
    public const string UnpublishAdverts = nameof(UnpublishAdverts);

    /// <summary>Read survey results (Phase 10).</summary>
    public const string SurveyResults = nameof(SurveyResults);

    /// <summary>Codebase audit B8 (10 Nov 2026): onboarding actions by permission (the pages stay open to task owners and HODs).</summary>
    public const string ViewOnboarding = nameof(ViewOnboarding);
    public const string ManageOnboarding = nameof(ManageOnboarding);
    public const string VerifyOnboardingDocuments = nameof(VerifyOnboardingDocuments);
    public const string CompleteOnboarding = nameof(CompleteOnboarding);

    /// <summary>Codebase audit: the HR decision on a probation.</summary>
    public const string DecideProbation = nameof(DecideProbation);

    /// <summary>Phase 20: open employees' electronic personnel files.</summary>
    public const string PersonnelFiles = nameof(PersonnelFiles);

    /// <summary>Phase 28 (docs/30): the employee master record and grades.</summary>
    public const string Employees = nameof(Employees);
    public const string ManageEmployees = nameof(ManageEmployees);
    public const string ExecutiveDashboard = nameof(ExecutiveDashboard); // docs/36 AI-3
    public const string Grades = nameof(Grades);
    public const string KnowledgeBase = nameof(KnowledgeBase); // docs/36 AI-7
    /// <summary>30 Nov 2026: the staff pages of Policies & procedures (staff, and the module switched on).</summary>
    public const string KnowledgePages = nameof(KnowledgePages);
    // 1 Dec 2026: staff pages of functions the Super Admin must switch on first (System settings → Modules in use).
    public const string MovementsPages = nameof(MovementsPages);
    public const string TeamPages = nameof(TeamPages);
    public const string SeparationsPages = nameof(SeparationsPages);
    public const string LeavePages = nameof(LeavePages);
    /// <summary>Open the Reports (Phase 11). HODs see only their own departments (decided by ReportService).</summary>
    public const string Reports = nameof(Reports);

    /// <summary>Phase 14: manage roles and permissions (Super Admin only).</summary>
    public const string RolesAndPermissions = nameof(RolesAndPermissions);

    /// <summary>See Roles &amp; permissions and the ATS settings read-only (the Admin by default; the Super Admin always).</summary>
    public const string SystemSettings = nameof(SystemSettings);

    /// <summary>Phase 16: change system settings and email templates (Super Admin).</summary>
    public const string ManageSystemSettings = nameof(ManageSystemSettings);

    /// <summary>Phase 16: the Backups screen (Super Admin).</summary>
    public const string Backups = nameof(Backups);

    /// <summary>Phase 15: change the ATS weights, bands and automatic-rejection rules (Super Admin only).</summary>
    public const string AtsConfiguration = nameof(AtsConfiguration);

    /// <summary>Registers the policies above. Called from Program.cs.</summary>
    public static AuthorizationBuilder AddGrsmsPolicies(this AuthorizationBuilder builder)
    {
        builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        builder.Services.AddSingleton<IAuthorizationHandler, ModuleOnHandler>();
        return builder
            .AddPermissionPolicy(MasterData, Permissions.ManageMasterData)
            .AddPermissionPolicy(UserAdmin, Permissions.ManageUsers)
            .AddPermissionPolicy(AuditTrail, Permissions.ViewAuditTrail)
            .AddPermissionPolicy(RecruitmentRequests, Permissions.ViewRecruitmentRequests)
            .AddPermissionPolicy(RaiseRecruitmentRequest, Permissions.RaiseRecruitmentRequests)
            .AddPermissionPolicy(Vacancies, Permissions.ViewVacancies)
            .AddPermissionPolicy(Adverts, Permissions.ViewAdverts)
            .AddPermissionPolicy(ReviewAdvertsHr, Permissions.ReviewAdvertsHr)
            .AddPermissionPolicy(PublishAdverts, Permissions.PublishAdverts)
            .AddPermissionPolicy(ReturnAdverts, Permissions.ReturnAdverts)
            .AddPermissionPolicy(UnpublishAdverts, Permissions.UnpublishAdverts)
            .AddPermissionPolicy(Applications, Permissions.ViewApplications)
            .AddPermissionPolicy(SurveyResults, Permissions.ViewSurveyResults)
            .AddPermissionPolicy(PersonnelFiles, Permissions.ViewPersonnelFiles)
            .AddPermissionPolicy(ViewOnboarding, Permissions.ViewOnboarding)
            .AddPermissionPolicy(ManageOnboarding, Permissions.ManageOnboarding)
            .AddPermissionPolicy(VerifyOnboardingDocuments, Permissions.VerifyOnboardingDocuments)
            .AddPermissionPolicy(CompleteOnboarding, Permissions.CompleteOnboarding)
            .AddPermissionPolicy(DecideProbation, Permissions.DecideProbation)
            .AddPermissionPolicy(Employees, Permissions.ViewEmployees)
            .AddPermissionPolicy(ExecutiveDashboard, Permissions.ViewExecutiveDashboard, SettingCatalogue.ExecutiveModule)
            .AddPermissionPolicy(ManageEmployees, Permissions.ManageEmployees)
            .AddPermissionPolicy(Grades, Permissions.ManageGrades)
            .AddPermissionPolicy(KnowledgeBase, Permissions.ManageKnowledge, SettingCatalogue.KnowledgeModule)
            .AddPermissionPolicy(Reports, Permissions.ViewReports)
            .AddPermissionPolicy(RolesAndPermissions, Permissions.ManagePermissions)
            .AddPermissionPolicy(SystemSettings, Permissions.ViewSystemSettings)
            .AddPermissionPolicy(ManageSystemSettings, Permissions.ManageSystemSettings)
            .AddPermissionPolicy(Backups, Permissions.ManageBackups)
            .AddPermissionPolicy(AtsConfiguration, Permissions.ConfigureAts)
            // 30 Nov 2026: the staff pages of Policies & procedures, only while the module is switched on.
            .AddPolicy(KnowledgePages, p => p.RequireAuthenticatedUser().RequireAssertion(IsStaff)
                .AddRequirements(new ModuleOnRequirement(SettingCatalogue.KnowledgeModule)))
            .AddPolicy(MovementsPages, p => p.RequireAuthenticatedUser().RequireAssertion(IsStaff)
                .AddRequirements(new ModuleOnRequirement(SettingCatalogue.MovementsModule)))
            .AddPolicy(LeavePages, p => p.RequireAuthenticatedUser().RequireAssertion(IsStaff)
                .AddRequirements(new ModuleOnRequirement(SettingCatalogue.LeaveModule)))
            .AddPolicy(SeparationsPages, p => p.RequireAuthenticatedUser().RequireAssertion(IsStaff)
                .AddRequirements(new ModuleOnRequirement(SettingCatalogue.SeparationsModule)))
            .AddPolicy(TeamPages, p => p.RequireAuthenticatedUser().RequireAssertion(IsStaff)
                .AddRequirements(new ModuleOnRequirement(SettingCatalogue.MyTeamModule)))
            .AddPolicy(Staff, p => p.RequireAuthenticatedUser().RequireAssertion(IsStaff));
    }

    /// <summary>Staff = signed in with any role other than Candidate (built-in or custom).</summary>
    private static bool IsStaff(AuthorizationHandlerContext c) =>
        !c.User.IsInRole(Roles.Candidate) && c.User.FindAll(System.Security.Claims.ClaimTypes.Role).Any();

    /// <param name="module">30 Nov 2026: a "Modules in use" switch (SettingCatalogue) that must also be on, or null.</param>
    private static AuthorizationBuilder AddPermissionPolicy(this AuthorizationBuilder builder, string policy, string permission, string? module = null) =>
        builder.AddPolicy(policy, p =>
        {
            p.RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(permission));
            if (module is not null) p.AddRequirements(new ModuleOnRequirement(module));
        });
}

/// <summary>30 Nov 2026 (UI clean-up): "this module is switched on" (System settings → Modules in use).</summary>
public sealed record ModuleOnRequirement(string SettingKey) : IAuthorizationRequirement;

/// <summary>Succeeds while the module's switch is on. Off: the page refuses and every link checked with the policy is hidden.</summary>
public sealed class ModuleOnHandler(Application.Settings.ISettingsStore settings) : AuthorizationHandler<ModuleOnRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ModuleOnRequirement requirement)
    {
        if (settings.GetBool(requirement.SettingKey)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>Phase 14: "the user must hold this permission".</summary>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>Phase 14: checks a <see cref="PermissionRequirement"/> against the roles the Super Admin has given it to.</summary>
public sealed class PermissionHandler(IPermissionStore store) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (CurrentUserService.HasPermission(context.User, requirement.Permission, store))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
