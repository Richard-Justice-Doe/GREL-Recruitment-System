using Grsms.Application.Adverts;
using Grsms.Application.Common;
using Grsms.Application.Common.Interfaces;
using Grsms.Application.Documents;
using Grsms.Application.Users;
using Grsms.Application.Vacancies;
using Grsms.Domain.Advertisements;
using Grsms.Domain.Applications;
using Grsms.Domain.Documents;
using Grsms.Domain.Organization;
using Grsms.Domain.Security;
using Grsms.Domain.Settings;
using Grsms.Domain.Vacancies;

namespace Grsms.Application.Applications;

/// <summary>
/// Candidate applications (Module 5): applying through a live advert, the applicant's own tracker and withdrawal,
/// and the staff side (list, review, "not successful").
///
/// WHO MAY DO WHAT (every rule is checked here, on the server):
///   * Apply / see own applications / withdraw : any signed-in person (candidates; GREL staff for internal jobs too).
///   * See applications                        : RO, HR Manager, MD, HR Administrator (all); a HOD (their departments).
///   * Start review / mark not successful      : Recruitment Officer or HR Manager, never on their own application.
/// Applicants never see staff comments or the internal reason for an outcome.
/// </summary>
public class ApplicationService(
    IApplicationRepository applications,
    IAdvertRepository adverts,
    IVacancyRepository vacancies,
    IRepository<Division> divisions,
    IRepository<Department> departments,
    IRepository<Site> sites,
    CandidateProfileService profiles,
    AttachmentService files,
    IUserDirectory users,
    INumberGenerator numbers,
    IUnitOfWork unitOfWork,
    ICurrentUserService me,
    AccessScope scope,
    WorkflowMailer mailer,
    IAppLinks links,
    AtsService ats,
    Settings.ISettingsStore settings)
{
    private const string ConflictMessage = "Someone else updated this application at the same moment. Please reload the page and try again.";

    /// <summary>1 Dec 2026: the Super Admin's switch for "Undo my withdrawal" (System settings → Modules in use). Off: a withdrawal is final.</summary>
    private bool UndoWithdrawalOn => settings.GetBool(SettingCatalogue.UndoWithdrawalModule);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private string MyId => me.UserId ?? throw new InvalidOperationException("No signed-in user.");
    private bool IsStaff => me.UserId is not null && !me.IsInRole(Roles.Candidate) && Roles.Staff.Any(me.IsInRole);
    private bool IsReviewer => ApplicationWorkflow.ReviewerRoles.Any(me.IsInRole);

    // ===================================================================== Applying

    /// <summary>
    /// Can the current user apply through this advert? Returns the reason if not, and their existing application if any.
    /// Used by the careers page to show the right button.
    /// </summary>
    public async Task<(bool CanApply, string? Reason, int? ExistingApplicationId)> GetApplyStatusAsync(string advertNumber, CancellationToken ct = default)
    {
        if (me.UserId is null) return (false, null, null);
        var (_, v, error) = await LoadAdvertAsync(advertNumber, ct);
        if (v is null) return (false, error, null);
        var existing = (await applications.ListAsync(a => a.VacancyId == v.Id && a.ApplicantUserId == MyId, ct)).FirstOrDefault();
        if (existing is null) return (true, null, null);
        return (false, existing.Status == ApplicationStatus.Withdrawn && UndoWithdrawalOn
            ? "You withdrew your application for this vacancy. Open it to undo the withdrawal."
            : "You have already applied for this vacancy.", existing.Id);
    }

    /// <summary>The apply page for an advert, or the reason the user cannot apply.</summary>
    public async Task<Result<ApplyFormDto>> GetApplyFormAsync(string advertNumber, CancellationToken ct = default)
    {
        var status = await GetApplyStatusAsync(advertNumber, ct);
        var form = new ApplyFormDto { AdvertNumber = advertNumber, Source = ApplicationSource.CareersPage };
        if (!status.CanApply) return Result.Failure<ApplyFormDto>(status.Reason ?? "This vacancy is not available.");
        await FillApplyFormAsync(form, ct);
        return Result.Success(form);
    }

    /// <summary>Fills the read-only parts of the apply page (job, profile summary, what is missing).</summary>
    public async Task FillApplyFormAsync(ApplyFormDto form, CancellationToken ct = default)
    {
        var (_, v, _) = await LoadAdvertAsync(form.AdvertNumber, ct);
        if (v is not null)
        {
            form.JobTitle = v.JobTitle;
            form.VacancyNumber = v.VacancyNumber;
            form.ClosingDate = v.ClosingDate;
            form.DepartmentName = (await departments.GetByIdAsync(v.DepartmentId, ct))?.Name ?? "";
            if (await vacancies.GetWithDetailsAsync(v.Id, ct) is { } details)
                form.Questions = details.KnockoutQuestions.OrderBy(q => q.Id).Select(q => (q.Id, q.Text)).ToList();
        }
        form.Profile = await profiles.GetMineAsync(ct);
    }

    /// <summary>
    /// Submits an application: checks eligibility and the profile, freezes a copy of the profile and documents on the
    /// application, and emails the applicant and the vacancy's recruiter.
    /// </summary>
    public async Task<Result<int>> ApplyAsync(ApplyFormDto form, CancellationToken ct = default)
    {
        var (advert, v, error) = await LoadAdvertAsync(form.AdvertNumber, ct);
        if (v is null || advert is null) return Result.Failure<int>(error ?? "This vacancy is not available.");
        if (await applications.AnyAsync(a => a.VacancyId == v.Id && a.ApplicantUserId == MyId, ct))
            return Result.Failure<int>("You have already applied for this vacancy.");
        if (!form.Confirm) return Result.Failure<int>("Tick the box to confirm your information is true and complete.");
        if (form.Source is null) return Result.Failure<int>("Tell us where you saw this job.");

        // Phase 15: every knockout question must be answered (the questions come from the vacancy, not from the form).
        var questions = (await vacancies.GetWithDetailsAsync(v.Id, ct))?.KnockoutQuestions.OrderBy(q => q.Id).ToList() ?? [];
        if (questions.Any(q => form.Answers.GetValueOrDefault(q.Id) is null))
            return Result.Failure<int>("Answer every question about the requirements (Yes or No).");

        var profile = await profiles.FindMineAsync(ct);
        var docs = profile is null ? [] : await files.ListAsync(AttachmentOwners.CandidateProfile, profile.Id, ct);
        var missing = CandidateProfileService.MissingFor(profile, docs);
        if (missing.Count > 0)
            return Result.Failure<int>($"Before applying, add {string.Join(", ", missing)} to your profile.");

        var contact = (await users.GetContactAsync(MyId, ct))!;
        var number = await numbers.NextAsync($"APP-{DateTime.UtcNow.Year}", ct); // before Add: it saves its own change
        var now = DateTime.UtcNow;
        var app = new JobApplication
        {
            ApplicationNumber = $"APP-{now.Year}-{number:00000}",
            VacancyId = v.Id,
            JobAdvertId = advert.Id,
            ApplicantUserId = MyId,
            IsInternal = IsStaff,
            Source = form.Source.Value,
            DivisionId = v.DivisionId,
            DepartmentId = v.DepartmentId,
            RequestingHodUserId = v.RequestingHodUserId,
            FullName = contact.FullName,
            Email = contact.Email,
            Phone = profile!.Phone!,
            Location = profile.Location,
            HighestEducation = profile.HighestEducation,
            FieldOfStudy = profile.FieldOfStudy,
            YearsExperience = profile.YearsExperience,
            CurrentEmployer = profile.CurrentEmployer,
            CurrentPosition = profile.CurrentPosition,
            Skills = profile.Skills,
            Certifications = profile.Certifications,
            LinkedInUrl = profile.LinkedInUrl,
            CoverLetter = string.IsNullOrWhiteSpace(form.CoverLetter) ? null : form.CoverLetter.Trim(),
            SubmittedAt = now,
            StatusChangedAt = now
        };
        app.RecordStep(ApplicationAction.Submitted, ApplicationStatus.Submitted, MyId, contact.FullName, null, now);
        foreach (var q in questions)
            app.KnockoutAnswers.Add(new KnockoutAnswer { Question = q.Text, Answer = form.Answers[q.Id] == true });
        applications.Add(app);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // A double click: the unique index (one application per person per vacancy) stopped the second copy.
            if (await applications.AnyAsync(a => a.VacancyId == v.Id && a.ApplicantUserId == MyId, ct))
                return Result.Failure<int>("You have already applied for this vacancy.");
            throw;
        }

        // Freeze copies of the CV and certificates on the application, so later profile changes don't alter what was sent.
        foreach (var doc in docs.Where(d => d.Category is AttachmentCategory.Cv or AttachmentCategory.Certificate))
        {
            var original = await files.OpenAsync(AttachmentOwners.CandidateProfile, profile.Id, doc.Id, ct);
            if (original is null) continue;
            await using (original.Content)
                await files.AddAsync(AttachmentOwners.JobApplication, app.Id, doc.Category, doc.FileName, original.Content, ct);
        }

        // Phase 15: the ATS reads the frozen CV, scores the application, and may reject it automatically. A rejection is
        // HELD for HR: the applicant is not told (their confirmation email below is the same either way).
        var screening = await ats.ScreenNewAsync(app.Id, ct);

        await mailer.TemplateToUserAsync(MyId, EmailTemplateCatalogue.ApplicationReceived,
            new Dictionary<string, string?> { ["JobTitle"] = v.JobTitle, ["ApplicationNumber"] = app.ApplicationNumber },
            links.MyApplication(app.Id), includeMe: true, ct);
        await mailer.ToUserAsync(v.RecruiterUserId, $"New application for {v.VacancyNumber}",
            $"{WorkflowMailer.Enc(contact.FullName)}{(app.IsInternal ? " (GREL staff)" : "")} applied for <b>{WorkflowMailer.Enc(v.JobTitle)}</b>." +
            (screening is null ? "" : $"<p>ATS match: <b>{screening.Overall}%</b> ({EnumText.Label(screening.Classification)}).</p>") +
            (screening?.AutoReject == true
                ? $"<p><b>The ATS rejected it automatically</b>: {WorkflowMailer.Enc(string.Join("; ", screening.RejectionReasons))}. " +
                  "The applicant has not been told. Please confirm the rejection or override it.</p>"
                : ""),
            links.Application(app.Id), $"Open application {app.ApplicationNumber}", ct);
        return Result.Success(app.Id);
    }

    // ===================================================================== The applicant's own view

    /// <summary>My applications. An ATS rejection waiting for HR shows as "Under review" (Phase 15).</summary>
    public async Task<IReadOnlyList<MyApplicationDto>> MyApplicationsAsync(CancellationToken ct = default) =>
        (await applications.ListForApplicantAsync(MyId, ct))
            .Select(a => a with { Status = ApplicationWorkflow.ShownToApplicant(a.Status) }).ToList();

    public async Task<MyApplicationDetailsDto?> GetMineAsync(int id, CancellationToken ct = default)
    {
        var a = await applications.GetWithHistoryAsync(id, ct);
        if (a is null || a.ApplicantUserId != MyId) return null;
        var v = (await vacancies.GetByIdAsync(a.VacancyId, ct))!;

        return new MyApplicationDetailsDto
        {
            Id = a.Id,
            ApplicationNumber = a.ApplicationNumber,
            JobTitle = v.JobTitle,
            DepartmentName = (await departments.GetByIdAsync(a.DepartmentId, ct))?.Name ?? "",
            SiteName = (await sites.GetByIdAsync(v.SiteId, ct))?.Name ?? "",
            ClosingDate = v.ClosingDate,
            // Phase 15: an ATS rejection waiting for HR is shown as "Under review"; the applicant is told only once HR decides.
            Status = ApplicationWorkflow.ShownToApplicant(a.Status),
            SubmittedAt = a.SubmittedAt,
            StatusChangedAt = a.StatusChangedAt,
            CoverLetter = a.CoverLetter,
            Source = a.Source,
            LastStageReached = a.Actions.SelectMany(x => new[] { x.FromStatus, x.ToStatus }).Append(a.Status)
                .Select(ApplicationWorkflow.ShownToApplicant)
                .Where(s => ApplicationWorkflow.TrackerStages.Contains(s))
                .MaxBy(s => ApplicationWorkflow.TrackerStages.ToList().IndexOf(s)),
            Documents = await files.ListAsync(AttachmentOwners.JobApplication, a.Id, ct),
            // Applicant-friendly wording only; staff comments are never shown here.
            Timeline = a.Actions.Where(x => !ApplicationWorkflow.HiddenFromApplicant(x.Action))
                .OrderBy(x => x.ActionAt).ThenBy(x => x.Id).Select(x => (x.Action switch
            {
                ApplicationAction.Submitted => "Application received",
                ApplicationAction.ReviewStarted => "Your application is being reviewed",
                ApplicationAction.NotSuccessful => "Outcome: not successful this time",
                ApplicationAction.Withdrawn => "You withdrew your application",
                ApplicationAction.WithdrawalUndone => "You took back your withdrawal",
                _ => EnumText.Label(x.Action)
            }, x.ActionAt)).ToList(),
            CanWithdraw = ApplicationWorkflow.CanWithdraw(a.Status),
            CanUndoWithdrawal = UndoWithdrawalOn && ApplicationWorkflow.CanUndoWithdrawal(a.Status, v, Today),
            WithdrawalCanBeUndone = UndoWithdrawalOn
        };
    }

    /// <summary>
    /// 30 November 2026: the applicant takes back their withdrawal while the vacancy is still open. The same application
    /// (same number, documents and history) returns to the status it had when it was withdrawn, and the recruiter is told.
    /// </summary>
    public async Task<Result> UndoWithdrawalAsync(int id, CancellationToken ct = default)
    {
        var a = await applications.GetWithHistoryAsync(id, ct);
        if (a is null || a.ApplicantUserId != MyId) return Result.Failure("Application not found.");
        if (!UndoWithdrawalOn) return Result.Failure("A withdrawal cannot be undone.");
        var v = await vacancies.GetByIdAsync(a.VacancyId, ct);
        if (v is null || !ApplicationWorkflow.CanUndoWithdrawal(a.Status, v, Today))
            return Result.Failure(a.Status == ApplicationStatus.Withdrawn
                ? "This vacancy is no longer accepting applications, so the withdrawal cannot be undone."
                : "This application is not withdrawn.");

        var back = a.Actions.Where(x => x.Action == ApplicationAction.Withdrawn).OrderBy(x => x.ActionAt).ThenBy(x => x.Id)
            .LastOrDefault()?.FromStatus ?? ApplicationStatus.Submitted;
        a.RecordStep(ApplicationAction.WithdrawalUndone, back, MyId, me.FullName ?? a.FullName, null, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded)
            await mailer.ToUserAsync(v.RecruiterUserId, $"{a.ApplicationNumber} is back: withdrawal undone",
                $"{WorkflowMailer.Enc(a.FullName)} took back their withdrawal for <b>{WorkflowMailer.Enc(v.JobTitle)}</b>. " +
                $"The application is back at <b>{WorkflowMailer.Enc(EnumText.Label(back))}</b>.",
                links.Application(a.Id), $"Open application {a.ApplicationNumber}", ct);
        return saved;
    }

    public async Task<Result> WithdrawAsync(int id, CancellationToken ct = default)
    {
        var a = await applications.GetWithHistoryAsync(id, ct);
        if (a is null || a.ApplicantUserId != MyId) return Result.Failure("Application not found.");
        if (!ApplicationWorkflow.CanWithdraw(a.Status)) return Result.Failure("This application can no longer be withdrawn.");

        a.RecordStep(ApplicationAction.Withdrawn, ApplicationStatus.Withdrawn, MyId, me.FullName ?? a.FullName, null, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded && await vacancies.GetByIdAsync(a.VacancyId, ct) is { } v)
            await mailer.ToUserAsync(v.RecruiterUserId, $"{a.ApplicationNumber} was withdrawn",
                $"{WorkflowMailer.Enc(a.FullName)} withdrew their application for <b>{WorkflowMailer.Enc(v.JobTitle)}</b>.",
                links.Application(a.Id), $"Open application {a.ApplicationNumber}", ct);
        return saved;
    }

    /// <summary>A document of one of my applications.</summary>
    public async Task<FileDownload?> OpenMyDocumentAsync(int id, int attachmentId, CancellationToken ct = default)
    {
        var a = await applications.GetByIdAsync(id, ct);
        return a is null || a.ApplicantUserId != MyId ? null : await files.OpenAsync(AttachmentOwners.JobApplication, id, attachmentId, ct);
    }

    // ===================================================================== Staff view

    public async Task<PagedResult<ApplicationListItemDto>> SearchAsync(ApplicationFilter filter, CancellationToken ct = default)
    {
        filter.Status = filter.Tab switch
        {
            "new" => ApplicationStatus.Submitted,
            "review" => ApplicationStatus.UnderReview,
            "auto" => ApplicationStatus.AutoRejected, // Phase 15: ATS rejections waiting for HR
            _ => filter.Status
        };
        return await applications.SearchAsync(filter, await scope.VisibilityAsync(ct), ct);
    }

    public async Task<ApplicationCounts> CountsAsync(CancellationToken ct = default) =>
        await applications.CountAsync(await scope.VisibilityAsync(ct), ct);

    public async Task<ApplicationDetailsDto?> GetDetailsAsync(int id, CancellationToken ct = default)
    {
        var a = await applications.GetWithHistoryAsync(id, ct);
        if (a is null || !await CanStaffSeeAsync(a, ct)) return null;

        var v = (await vacancies.GetByIdAsync(a.VacancyId, ct))!;
        var advert = a.JobAdvertId is int advertId ? await adverts.GetByIdAsync(advertId, ct) : null;
        var hod = await users.GetDisplayNamesAsync(new[] { a.RequestingHodUserId, a.AtsDecisionByUserId }.OfType<string>(), ct);
        var own = a.ApplicantUserId == me.UserId;

        return new ApplicationDetailsDto
        {
            Id = a.Id,
            ApplicationNumber = a.ApplicationNumber,
            Status = a.Status,
            SubmittedAt = a.SubmittedAt,
            IsInternal = a.IsInternal,
            Source = a.Source,
            AdvertId = advert?.Id,
            AdvertNumber = advert?.AdvertNumber,
            VacancyId = v.Id,
            VacancyNumber = v.VacancyNumber,
            JobTitle = v.JobTitle,
            DivisionName = (await divisions.GetByIdAsync(a.DivisionId, ct))?.Name ?? "?",
            DepartmentName = (await departments.GetByIdAsync(a.DepartmentId, ct))?.Name ?? "?",
            RequestingHodName = hod.GetValueOrDefault(a.RequestingHodUserId) ?? "?",
            FullName = a.FullName,
            Email = a.Email,
            Phone = a.Phone,
            Location = a.Location,
            HighestEducation = a.HighestEducation,
            FieldOfStudy = a.FieldOfStudy,
            YearsExperience = a.YearsExperience,
            CurrentEmployer = a.CurrentEmployer,
            CurrentPosition = a.CurrentPosition,
            Skills = Lines(a.Skills),
            Certifications = Lines(a.Certifications),
            LinkedInUrl = a.LinkedInUrl,
            CoverLetter = a.CoverLetter,
            OutcomeReason = a.OutcomeReason,
            Screening = a.ReadScreening(),
            Cv = a.ReadCv(),
            KnockoutAnswers = a.KnockoutInputs(),
            AtsDecision = a.AtsDecision,
            AtsRejectionReason = a.AtsRejectionReason,
            AtsDecisionNote = a.AtsDecisionNote,
            AtsDecisionByName = a.AtsDecisionByUserId is { } decider ? hod.GetValueOrDefault(decider) : null,
            AtsDecisionAt = a.AtsDecisionAt,
            CanDecideAts = IsReviewer && !own && ApplicationWorkflow.CanDecideAtsRejection(a.Status),
            RecruiterRecommendation = a.RecruiterRecommendation,
            RecruiterNote = a.RecruiterNote,
            HodRecommendation = a.HodRecommendation,
            HodNote = a.HodNote,
            Documents = await files.ListAsync(AttachmentOwners.JobApplication, a.Id, ct),
            History = a.Actions.OrderBy(x => x.ActionAt).ThenBy(x => x.Id)
                .Select(x => new ApplicationHistoryDto(x.Action, x.FromStatus, x.ToStatus, x.ActorName, x.Comments, x.ActionAt)).ToList(),
            CanStartReview = IsReviewer && !own && ApplicationWorkflow.CanStartReview(a.Status),
            CanMarkNotSuccessful = IsReviewer && !own && ApplicationWorkflow.CanMarkNotSuccessful(a.Status),
            ActionBlockedReason = own && IsReviewer ? "This is your own application, so another reviewer must handle it." : null
        };
    }

    public async Task<Result> StartReviewAsync(int id, CancellationToken ct = default)
    {
        var (a, error) = await LoadForReviewerAsync(id, ApplicationWorkflow.CanStartReview, "Only newly received applications can be moved to review.", ct);
        if (a is null) return Result.Failure(error!);
        a.RecordStep(ApplicationAction.ReviewStarted, ApplicationStatus.UnderReview, MyId, scope.UserName, null, DateTime.UtcNow);
        return await SaveAsync(ct);
    }

    /// <summary>Ends an application with an internal reason. The applicant receives a polite email without the reason.</summary>
    public async Task<Result> MarkNotSuccessfulAsync(int id, string? reason, CancellationToken ct = default)
    {
        var (a, error) = await LoadForReviewerAsync(id, ApplicationWorkflow.CanMarkNotSuccessful, "This application can no longer be marked not successful here.", ct);
        if (a is null) return Result.Failure(error!);
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (reason is null || reason.Length < 5) return Result.Failure("Record the reason (for internal use; the applicant does not see it).");
        if (reason.Length > 2000) return Result.Failure("The reason must be 2,000 characters or fewer.");

        a.OutcomeReason = reason;
        a.RecordStep(ApplicationAction.NotSuccessful, ApplicationStatus.NotSuccessful, MyId, scope.UserName, reason, DateTime.UtcNow);
        var saved = await SaveAsync(ct);
        if (saved.Succeeded && await vacancies.GetByIdAsync(a.VacancyId, ct) is { } v)
            await mailer.TemplateToUserAsync(a.ApplicantUserId, EmailTemplateCatalogue.NotSuccessful,
                new Dictionary<string, string?> { ["JobTitle"] = v.JobTitle }, links.MyApplication(a.Id), ct: ct);
        return saved;
    }

    /// <summary>A document of an application, for staff who may see the application.</summary>
    public async Task<FileDownload?> OpenDocumentAsync(int id, int attachmentId, CancellationToken ct = default)
    {
        var a = await applications.GetByIdAsync(id, ct);
        return a is null || !await CanStaffSeeAsync(a, ct) ? null : await files.OpenAsync(AttachmentOwners.JobApplication, id, attachmentId, ct);
    }

    // ===================================================================== Helpers

    /// <summary>Loads a running advert and its vacancy, and checks the current user may apply through it.</summary>
    private async Task<(JobAdvert? Advert, Vacancy? Vacancy, string? Error)> LoadAdvertAsync(string advertNumber, CancellationToken ct)
    {
        var advert = await adverts.FindByNumberAsync(advertNumber ?? "", ct);
        if (advert is null) return (null, null, "This vacancy is not available.");
        var v = await vacancies.GetByIdAsync(advert.VacancyId, ct);
        if (v is null) return (null, null, "This vacancy is not available.");
        var posted = advert.Channels.Where(c => c.Status == ChannelPostStatus.Posted).Select(c => c.Channel);
        var why = ApplicationWorkflow.WhyCannotApply(v, advert, posted, IsStaff, Today);
        return why is null ? (advert, v, null) : (null, null, why);
    }

    private async Task<bool> CanStaffSeeAsync(JobApplication a, CancellationToken ct) =>
        Roles.Staff.Any(me.IsInRole) && !me.IsInRole(Roles.Candidate) &&
        (me.HasPermission(Permissions.SeeAllDepartments) || me.IsInRole(Roles.HeadOfDepartment)) &&
        AccessScope.CanSee(await scope.VisibilityAsync(ct), a.DepartmentId, null);

    private async Task<(JobApplication? Application, string? Error)> LoadForReviewerAsync(int id, Func<ApplicationStatus, bool> allowed,
        string notAllowed, CancellationToken ct)
    {
        if (!IsReviewer) return (null, "Only a Recruitment Officer or HR Manager can do this.");
        var a = await applications.GetWithHistoryAsync(id, ct);
        if (a is null) return (null, "Application not found.");
        if (a.ApplicantUserId == MyId) return (null, "This is your own application, so another reviewer must handle it.");
        return allowed(a.Status) ? (a, null) : (null, notAllowed);
    }

    private static IReadOnlyList<string> Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private Task<Result> SaveAsync(CancellationToken ct) => unitOfWork.TrySaveAsync(ConflictMessage, ct);
}
