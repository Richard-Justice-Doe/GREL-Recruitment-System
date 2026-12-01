using Grsms.Application.Common;
using Grsms.Application.Common.Interfaces;
using Grsms.Application.Organization;
using Grsms.Application.Recruitment;
using Grsms.Application.Users;
using Grsms.Domain.Organization;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;
using Grsms.Domain.Vacancies;

namespace Grsms.Application.Vacancies;

/// <summary>
/// Vacancy Management (Module 3).
///
/// WHO MAY DO WHAT (checked here, on the server):
///   * Create (from a request approved for recruitment), edit, publish : Recruitment Officer; editing only while Draft.
///                                                        No approval (17 Nov 2026): the MD's approval of the request is the last.
///   * Approve (= publish) or return a vacancy pending from the earlier workflow: HR Manager, never the person who submitted it.
///   * Close, reopen, archive                           : Recruitment Officer or HR Manager.
///   * See                                              : RO, HR Manager, MD, HR Administrator (all);
///                                                        a HOD (their departments' vacancies).
///   * Automatic closing when the closing date passes   : the system (see <see cref="CloseExpiredAsync"/>).
/// </summary>
public class VacancyService(
    IVacancyRepository vacancies,
    IRecruitmentRequestRepository requests,
    IRepository<Department> departments,
    IRepository<Division> divisions,
    IRepository<Unit> units,
    IRepository<Site> sites,
    IUserDirectory users,
    INumberGenerator numbers,
    IUnitOfWork unitOfWork,
    AccessScope scope,
    WorkflowMailer mailer,
    IAppLinks links,
    Settings.ISettingsStore settings)
{
    private const string ConflictMessage = "Someone else updated this vacancy at the same moment. Please reload the page and try again.";

    /// <summary>Most skills/certifications allowed in one list, and the longest single entry.</summary>
    private const int MaxListItems = 30, MaxItemLength = 100, MaxKnockoutQuestions = 10, MaxQuestionLength = 300;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private bool IsRecruiter => scope.IsInRole(Roles.RecruitmentOfficer);

    /// <summary>1 Dec 2026: true while the system creates a vacancy by itself (see <see cref="CreateAutomaticallyAsync"/>).</summary>
    private bool _system;

    /// <summary>
    /// 1 Dec 2026 ("Move stages on automatically"): the Managing Director has given the last approval, so the vacancy is created as a
    /// Draft from everything on the request, owned by the Recruitment Officer who reviewed it. They check it and publish it (publishing
    /// stays a person's decision). Returns the vacancy id, or null when it was not created (switch off, no Recruitment Officer on the
    /// request, or the carried-over details need correcting: then the Recruitment Officer creates it by hand as before).
    /// </summary>
    public async Task<int?> CreateAutomaticallyAsync(int recruitmentRequestId, CancellationToken ct = default)
    {
        if (!settings.GetBool(Domain.Settings.SettingCatalogue.AutoAdvanceModule)) return null;
        var request = await requests.GetByIdAsync(recruitmentRequestId, ct);
        if (request?.AssignedRecruiterUserId is not { } owner) return null;
        _system = true;
        try
        {
            var form = await GetNewFormAsync(recruitmentRequestId, ct);
            if (!form.Succeeded) return null;
            form.Value!.OwnerUserId = owner;
            var created = await CreateAsync(form.Value, ct);
            if (!created.Succeeded) return null;
            var v = (await vacancies.GetByIdAsync(created.Value, ct))!;
            await mailer.ToUserAsync(owner, $"{v.VacancyNumber} created: check and publish",
                $"Recruitment request <b>{WorkflowMailer.Enc(request.RequestNumber)}</b> is fully approved, so vacancy <b>{WorkflowMailer.Enc(v.VacancyNumber)}</b> " +
                $"({WorkflowMailer.Enc(v.JobTitle)}) was created automatically from it, closing {v.ClosingDate:dd MMM yyyy}." +
                WorkflowMailer.NextStep("Vacancy created", "Check the vacancy and publish it", "Recruitment Officer"),
                links.Vacancy(v.Id), $"Open vacancy {v.VacancyNumber}", ct);
            return v.Id;
        }
        finally
        {
            _system = false;
        }
    }
    private bool IsManager => VacancyWorkflow.ManagerRoles.Any(scope.IsInRole);

    // ===================================================================== Lists and counts

    /// <summary>The Vacancies list for the chosen tab ("open", "pending" or "all").</summary>
    public async Task<PagedResult<VacancyListItemDto>> SearchAsync(VacancyFilter filter, CancellationToken ct = default)
    {
        IReadOnlyCollection<VacancyStatus>? statuses = filter.Tab switch
        {
            "open" => [VacancyStatus.Published],
            "pending" => [VacancyStatus.PendingApproval],
            _ => null // "all": every status (the Status filter may narrow it)
        };
        return await vacancies.SearchAsync(filter, await scope.VisibilityAsync(ct), statuses, ct);
    }

    /// <summary>Approved requests that still need a vacancy ("Awaiting a vacancy" tab).</summary>
    public async Task<IReadOnlyList<ApprovedRequestDto>> GetApprovedRequestsWithoutVacancyAsync(CancellationToken ct = default) =>
        await vacancies.GetApprovedRequestsWithoutVacancyAsync(await scope.VisibilityAsync(ct), ct);

    /// <summary>Numbers for the tabs and the home page.</summary>
    public async Task<(int Open, int Pending, int AwaitingVacancy)> CountsAsync(CancellationToken ct = default)
    {
        var open = (await SearchAsync(new VacancyFilter { Tab = "open", PageSize = 1 }, ct)).TotalCount;
        var pending = (await SearchAsync(new VacancyFilter { Tab = "pending", PageSize = 1 }, ct)).TotalCount;
        var awaiting = (await GetApprovedRequestsWithoutVacancyAsync(ct)).Count;
        return (open, pending, awaiting);
    }

    // ===================================================================== Details

    public async Task<VacancyDetailsDto?> GetDetailsAsync(int id, CancellationToken ct = default)
    {
        var v = await vacancies.GetWithDetailsAsync(id, ct);
        if (v is null || !AccessScope.CanSee(await scope.VisibilityAsync(ct), v.DepartmentId, v.RecruiterUserId)) return null;

        var request = await requests.GetByIdAsync(v.RecruitmentRequestId, ct);
        var dept = await departments.GetByIdAsync(v.DepartmentId, ct);
        var unit = v.UnitId is int uid ? await units.GetByIdAsync(uid, ct) : null;
        var site = await sites.GetByIdAsync(v.SiteId, ct);
        var names = await users.GetDisplayNamesAsync(new[] { v.RecruiterUserId, v.ReportingManagerUserId, v.RequestingHodUserId }.OfType<string>(), ct);
        var division = await divisions.GetByIdAsync(v.DivisionId, ct);

        var history = v.Actions.OrderBy(a => a.ActionAt).ThenBy(a => a.Id).ToList();
        var submitter = LastSubmitter(v);
        var isApprover = scope.IsInRole(VacancyWorkflow.ApproverRole);
        var pending = VacancyWorkflow.CanDecide(v.Status);
        var lastAction = history.LastOrDefault();

        return new VacancyDetailsDto
        {
            Id = v.Id,
            VacancyNumber = v.VacancyNumber,
            RequisitionNumber = v.RequisitionNumber,
            Status = v.Status,
            StatusChangedAt = v.StatusChangedAt,
            RecruitmentRequestId = v.RecruitmentRequestId,
            RequestNumber = request?.RequestNumber ?? "?",
            JobTitle = v.JobTitle,
            DepartmentId = v.DepartmentId,
            DivisionName = division?.Name ?? "?",
            DepartmentName = dept?.Name ?? "?",
            RequestingHodName = names.GetValueOrDefault(v.RequestingHodUserId) ?? "?",
            UnitName = unit?.Name,
            SiteName = site?.Name ?? "?",
            ReportingManagerName = v.ReportingManagerUserId is null ? null : names.GetValueOrDefault(v.ReportingManagerUserId),
            EmploymentType = v.EmploymentType,
            NumberOfPositions = v.NumberOfPositions,
            VacancyType = v.VacancyType,
            JobDescription = v.JobDescription,
            MinimumEducation = v.MinimumEducation,
            FieldOfStudy = v.FieldOfStudy,
            QualificationNotes = v.QualificationNotes,
            MinYearsExperience = v.MinYearsExperience,
            ExperienceNotes = v.ExperienceNotes,
            Requirements = v.Requirements
                .OrderBy(r => r.Type).ThenByDescending(r => r.IsEssential).ThenBy(r => r.Id)
                .Select(r => new VacancyRequirementDto(r.Type, r.Name, r.IsEssential))
                .ToList(),
            KnockoutQuestions = v.KnockoutQuestions.OrderBy(q => q.Id).Select(q => q.Text)
                .ToList(),
            SalaryMin = v.SalaryMin,
            SalaryMax = v.SalaryMax,
            ShowSalary = v.ShowSalary,
            ClosingDate = v.ClosingDate,
            PublishedAt = v.PublishedAt,
            ClosedAt = v.ClosedAt,
            RecruiterName = names.GetValueOrDefault(v.RecruiterUserId) ?? "?",
            History = history.Select(a => new VacancyHistoryDto(a.Action, a.FromStatus, a.ToStatus, a.ActorName, a.Comments, a.ActionAt)).ToList(),
            IsOpenForApplications = VacancyWorkflow.IsOpenForApplications(v, Today),
            DaysToClosing = v.ClosingDate.DayNumber - Today.DayNumber,
            ReturnComments = v.Status == VacancyStatus.Draft && lastAction?.Action == VacancyAction.Returned ? lastAction.Comments : null,
            CanEdit = VacancyWorkflow.IsEditable(v.Status) && IsRecruiter,
            CanPublish = VacancyWorkflow.CanPublish(v.Status) && IsRecruiter,
            CanDecide = pending && isApprover && submitter != scope.UserId,
            DecisionBlockedReason = pending && isApprover && submitter == scope.UserId
                ? "You submitted this vacancy, so another HR Manager must approve it."
                : null,
            CanClose = VacancyWorkflow.CanClose(v.Status) && IsManager,
            CanReopen = VacancyWorkflow.CanReopen(v.Status) && IsManager,
            CanArchive = VacancyWorkflow.CanArchive(v.Status) && IsManager
        };
    }

    // ===================================================================== Form

    /// <summary>A new vacancy form pre-filled from an approved request.</summary>
    public async Task<Result<VacancyFormDto>> GetNewFormAsync(int recruitmentRequestId, CancellationToken ct = default)
    {
        var (request, error) = await LoadRequestForNewVacancyAsync(recruitmentRequestId, ct);
        if (request is null) return Result.Failure<VacancyFormDto>(error!);

        var dept = await departments.GetByIdAsync(request.DepartmentId, ct);

        // QF-81-11: everything the department wrote on the request is carried over, so HR starts from the approved form.
        // Driving licence: Mandatory → essential certification + knockout question (applicants without one are screened
        // out); Desirable → nice-to-have certification only; Not needed → nothing.
        var licenceText = $"Driving licence{(request.DrivingLicenceClass is { } cls ? $" (class {cls})" : "")}";
        var licence = request.DrivingLicence == DrivingLicenceRequirement.Mandatory ? licenceText : null;
        var desirableLicence = request.DrivingLicence == DrivingLicenceRequirement.Desirable ? licenceText : null;
        var trainingNote = request.TrainingLevel is { } training ? $"Level of training: {training}" : null;
        var form = new VacancyFormDto
        {
            RecruitmentRequestId = request.Id,
            JobTitle = request.PositionTitle,
            UnitId = request.UnitId,
            SiteId = request.SiteId,
            ReportingManagerUserId = dept?.HeadOfDepartmentUserId,
            OwnerUserId = request.AssignedRecruiterUserId ?? scope.UserId,
            JobDescription = Truncate(RichText.ToPlainText(request.PostDescription), JobDescriptionMaxLength) ?? "",
            MinimumEducation = request.EducationLevel ?? EducationLevel.None,
            FieldOfStudy = Truncate(request.QualificationCategory, 200),
            QualificationNotes = trainingNote,
            MinYearsExperience = request.MinYearsExperience ?? 0,
            ExperienceNotes = Truncate(request.ProfessionalExperience, 1000),
            EssentialCertifications = string.Join("\n", SplitLines(request.CertificateRequired).Append(licence).OfType<string>()),
            DesirableCertifications = desirableLicence,
            // Phase 16: the advertising window and suggested knockout questions come from System settings.
            ClosingDate = Today.AddDays(settings.GetInt(Domain.Settings.SettingCatalogue.VacancyClosingDays)),
            KnockoutQuestions = string.Join("\n", SplitLines(settings.Get(Domain.Settings.SettingCatalogue.DefaultKnockoutQuestions))
                .Append(licence is null ? null : $"Do you hold a valid {(request.DrivingLicenceClass is { } c ? $"class {c} " : "")}driving licence?")
                .OfType<string>())
        };
        FillReadOnlyFields(form, request, dept);
        return Result.Success(form);
    }

    /// <summary>Recruitment Officers who can own a vacancy.</summary>
    public Task<IReadOnlyList<LookupItem>> GetOwnersAsync(CancellationToken ct = default) =>
        users.GetActiveUsersInRoleAsync(Roles.RecruitmentOfficer, ct);

    /// <summary>Loads a Draft vacancy into the edit form.</summary>
    public async Task<VacancyFormDto?> GetForEditAsync(int id, CancellationToken ct = default)
    {
        if (!IsRecruiter) return null;
        var v = await vacancies.GetWithDetailsAsync(id, ct);
        if (v is null || !VacancyWorkflow.IsEditable(v.Status)) return null;

        var request = (await requests.GetByIdAsync(v.RecruitmentRequestId, ct))!;
        var form = new VacancyFormDto
        {
            Id = v.Id,
            RecruitmentRequestId = v.RecruitmentRequestId,
            JobTitle = v.JobTitle,
            UnitId = v.UnitId,
            SiteId = v.SiteId,
            ReportingManagerUserId = v.ReportingManagerUserId,
            OwnerUserId = v.RecruiterUserId,
            RequisitionNumber = v.RequisitionNumber,
            VacancyType = v.VacancyType,
            JobDescription = v.JobDescription,
            MinimumEducation = v.MinimumEducation,
            FieldOfStudy = v.FieldOfStudy,
            QualificationNotes = v.QualificationNotes,
            MinYearsExperience = v.MinYearsExperience,
            ExperienceNotes = v.ExperienceNotes,
            EssentialSkills = Lines(v, RequirementType.Skill, essential: true),
            DesirableSkills = Lines(v, RequirementType.Skill, essential: false),
            EssentialCertifications = Lines(v, RequirementType.Certification, essential: true),
            DesirableCertifications = Lines(v, RequirementType.Certification, essential: false),
            KnockoutQuestions = string.Join("\n", v.KnockoutQuestions.OrderBy(q => q.Id).Select(q => q.Text)),
            SalaryMin = v.SalaryMin,
            SalaryMax = v.SalaryMax,
            ShowSalary = v.ShowSalary,
            ClosingDate = v.ClosingDate
        };
        FillReadOnlyFields(form, request, await departments.GetByIdAsync(v.DepartmentId, ct));
        return form;
    }

    /// <summary>Refills the read-only parts of a posted form (they are never trusted from the browser).</summary>
    public async Task RefreshReadOnlyFieldsAsync(VacancyFormDto form, CancellationToken ct = default)
    {
        var request = await requests.GetByIdAsync(form.RecruitmentRequestId, ct);
        if (request is not null) FillReadOnlyFields(form, request, await departments.GetByIdAsync(request.DepartmentId, ct));
    }

    public async Task<IReadOnlyList<LookupItem>> GetUnitsAsync(int departmentId, CancellationToken ct = default) =>
        (await units.ListAsync(u => u.DepartmentId == departmentId && u.IsActive, ct))
            .OrderBy(u => u.Name).Select(u => new LookupItem(u.Id.ToString(), u.Name)).ToList();

    public async Task<IReadOnlyList<LookupItem>> GetSitesAsync(CancellationToken ct = default) =>
        (await sites.ListAsync(s => s.IsActive, ct))
            .OrderBy(s => s.Name).Select(s => new LookupItem(s.Id.ToString(), s.Name)).ToList();

    /// <summary>Possible reporting managers: the department's active staff, with its HOD always included.</summary>
    public async Task<IReadOnlyList<LookupItem>> GetReportingManagersAsync(int departmentId, CancellationToken ct = default)
    {
        var list = (await users.GetActiveStaffAsync(departmentId, ct)).ToList();
        var hodId = (await departments.GetByIdAsync(departmentId, ct))?.HeadOfDepartmentUserId;
        if (hodId is not null && list.All(l => l.Value != hodId))
        {
            var name = (await users.GetDisplayNamesAsync([hodId], ct)).GetValueOrDefault(hodId);
            if (name is not null) list.Insert(0, new LookupItem(hodId, name + " (Head of Department)"));
        }
        return list;
    }

    // ===================================================================== Create / edit / submit (Recruitment Officer)

    public async Task<Result<int>> CreateAsync(VacancyFormDto form, CancellationToken ct = default)
    {
        var (request, error) = await LoadRequestForNewVacancyAsync(form.RecruitmentRequestId, ct);
        if (request is null) return Result.Failure<int>(error!);

        Normalize(form);
        form.OwnerUserId ??= request.AssignedRecruiterUserId ?? scope.UserId; // default owner: the person converting the request
        var errors = await ValidateAsync(form, request.DepartmentId, ct);
        if (errors.Count > 0) return Result.Failure<int>([.. errors]);

        var now = DateTime.UtcNow;
        var number = await numbers.NextAsync($"VAC-{now.Year}", ct); // before Add: it saves its own change
        var requisition = await numbers.NextAsync($"JRN-{now.Year}", ct); // the Job Requisition Number recruitment runs under
        var v = new Vacancy
        {
            VacancyNumber = $"VAC-{now.Year}-{number:0000}",
            RequisitionNumber = $"JRN-{now.Year}-{requisition:0000}",
            RecruitmentRequestId = request.Id,
            DivisionId = request.DivisionId,
            DepartmentId = request.DepartmentId,
            // The department's HOD (who reviewed the request at stage 1); the requester only if no HOD is set.
            RequestingHodUserId = (await departments.GetByIdAsync(request.DepartmentId, ct))?.HeadOfDepartmentUserId ?? request.RequestedByUserId,
            EmploymentType = request.EmploymentType,
            NumberOfPositions = request.NumberOfPositions,
            Status = VacancyStatus.Draft,
            StatusChangedAt = now
        };
        Apply(form, v);
        v.RecordStep(VacancyAction.Created, VacancyStatus.Draft, _system ? null : scope.UserId, _system ? "System" : scope.UserName,
            $"Created {(_system ? "automatically " : "")}from request {request.RequestNumber}", now);

        vacancies.Add(v);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(v.Id);
    }

    public async Task<Result> UpdateAsync(VacancyFormDto form, CancellationToken ct = default)
    {
        if (!IsRecruiter) return Result.Failure("Only a Recruitment Officer can edit vacancies.");
        var v = await vacancies.GetWithDetailsAsync(form.Id, ct);
        if (v is null) return Result.Failure("Vacancy not found.");
        if (!VacancyWorkflow.IsEditable(v.Status)) return Result.Failure("Only draft vacancies can be edited.");

        Normalize(form);
        form.OwnerUserId ??= v.RecruiterUserId; // owner unchanged when the form does not send one
        var errors = await ValidateAsync(form, v.DepartmentId, ct);
        if (errors.Count > 0) return Result.Failure([.. errors]);

        Apply(form, v);
        v.Version = Guid.NewGuid();
        return await SaveAsync(ct);
    }

    /// <summary>
    /// 17 Nov 2026: the Recruitment Officer publishes the vacancy. No approval: the MD's approval of the request was the last one.
    /// Also publishes a vacancy still pending from the earlier HR Manager approval step.
    /// </summary>
    public async Task<Result> PublishAsync(int id, CancellationToken ct = default)
    {
        if (!IsRecruiter) return Result.Failure("Only a Recruitment Officer can publish vacancies.");
        var v = await vacancies.GetWithDetailsAsync(id, ct);
        if (v is null) return Result.Failure("Vacancy not found.");
        if (!VacancyWorkflow.CanPublish(v.Status)) return Result.Failure("This vacancy has already been published.");
        if (v.ClosingDate <= Today) return Result.Failure("The closing date must be in the future. Edit the vacancy first.");

        var now = DateTime.UtcNow;
        v.PublishedAt = now;
        v.RecordStep(VacancyAction.PublishedByRecruiter, VacancyStatus.Published, scope.UserId, scope.UserName, null, now);
        var saved = await SaveAsync(ct);
        if (!saved.Succeeded) return saved;

        var html = $"The vacancy <b>{WorkflowMailer.Enc(v.JobTitle)}</b> has been published by the Recruitment Officer. It closes on {v.ClosingDate:dd MMM yyyy}." +
            WorkflowMailer.NextStep("Vacancy published", "Create and publish the job advertisement", "Recruitment Officer");
        var link = links.Vacancy(v.Id);
        if (v.RecruiterUserId != scope.UserId)
            await mailer.ToUserAsync(v.RecruiterUserId, $"{v.VacancyNumber} published", html, link, $"Open vacancy {v.VacancyNumber}", ct);
        await mailer.ToUserAsync((await departments.GetByIdAsync(v.DepartmentId, ct))?.HeadOfDepartmentUserId,
            $"{v.VacancyNumber} published", html, link, $"Open vacancy {v.VacancyNumber}", ct);
        return saved;
    }

    // ===================================================================== Approve / return (HR Manager): earlier workflow only

    public async Task<Result> DecideAsync(int id, VacancyDecisionDto dto, CancellationToken ct = default)
    {
        var v = await vacancies.GetWithDetailsAsync(id, ct);
        if (v is null || !AccessScope.CanSee(await scope.VisibilityAsync(ct), v.DepartmentId, v.RecruiterUserId))
            return Result.Failure("Vacancy not found.");
        if (v.Status != dto.ExpectedStatus)
            return Result.Failure($"This vacancy has already moved on (it is now '{v.Status}'). Please reload the page.");
        if (!VacancyWorkflow.CanDecide(v.Status)) return Result.Failure("This vacancy is not waiting for approval.");
        if (!scope.IsInRole(VacancyWorkflow.ApproverRole)) return Result.Failure("Only an HR Manager can approve vacancies.");
        if (LastSubmitter(v) == scope.UserId) return Result.Failure("You submitted this vacancy, so another HR Manager must approve it.");

        var comments = string.IsNullOrWhiteSpace(dto.Comments) ? null : dto.Comments.Trim();
        var now = DateTime.UtcNow;
        var submitter = LastSubmitter(v);

        if (dto.Decision == VacancyDecision.Approve)
        {
            if (v.ClosingDate < Today)
                return Result.Failure("The closing date has already passed. Return the vacancy so the Recruitment Officer can set a new date.");

            v.PublishedAt = now;
            v.RecordStep(VacancyAction.Published, VacancyStatus.Published, scope.UserId, scope.UserName, comments, now);
            var saved = await SaveAsync(ct);
            if (saved.Succeeded)
            {
                var html = $"The vacancy <b>{WorkflowMailer.Enc(v.JobTitle)}</b> has been approved and published. It closes on {v.ClosingDate:dd MMM yyyy}." +
                    WorkflowMailer.NextStep("Vacancy approved and published", "Create the job advert", "Recruitment Officer");
                var link = links.Vacancy(v.Id);
                await mailer.ToUserAsync(v.RecruiterUserId, $"{v.VacancyNumber} published", html, link, $"Open vacancy {v.VacancyNumber}", ct);
                if (submitter != v.RecruiterUserId)
                    await mailer.ToUserAsync(submitter, $"{v.VacancyNumber} published", html, link, $"Open vacancy {v.VacancyNumber}", ct);
                await mailer.ToUserAsync((await departments.GetByIdAsync(v.DepartmentId, ct))?.HeadOfDepartmentUserId,
                    $"{v.VacancyNumber} published", html, link, $"Open vacancy {v.VacancyNumber}", ct);
            }
            return saved;
        }

        if (dto.Decision == VacancyDecision.Return)
        {
            if (comments is null || comments.Length < 5)
                return Result.Failure("Please explain what needs changing in the comments.");

            v.RecordStep(VacancyAction.Returned, VacancyStatus.Draft, scope.UserId, scope.UserName, comments, now);
            var saved = await SaveAsync(ct);
            if (saved.Succeeded)
                await mailer.ToUserAsync(submitter, $"{v.VacancyNumber} was returned for changes",
                    $"The vacancy <b>{WorkflowMailer.Enc(v.JobTitle)}</b> was returned.<p><i>Comments:</i> {WorkflowMailer.Enc(comments)}</p>",
                    links.Vacancy(v.Id), $"Open vacancy {v.VacancyNumber}", ct);
            return saved;
        }

        return Result.Failure("Choose Approve or Return for changes.");
    }

    // ===================================================================== Close / reopen / archive (RO or HR Manager)

    public async Task<Result> CloseAsync(int id, string? reason, CancellationToken ct = default)
    {
        var (v, error) = await LoadForManagerAsync(id, VacancyWorkflow.CanClose, "Only published vacancies can be closed.", ct);
        if (v is null) return Result.Failure(error!);

        var now = DateTime.UtcNow;
        v.ClosedAt = now;
        v.RecordStep(VacancyAction.Closed, VacancyStatus.Closed, scope.UserId, scope.UserName, Clean(reason), now);
        return await SaveAsync(ct);
    }

    /// <summary>Reopens a closed vacancy with a new closing date (e.g. too few applicants).</summary>
    public async Task<Result> ReopenAsync(int id, DateOnly? newClosingDate, CancellationToken ct = default)
    {
        var (v, error) = await LoadForManagerAsync(id, VacancyWorkflow.CanReopen, "Only closed vacancies can be reopened.", ct);
        if (v is null) return Result.Failure(error!);
        if (newClosingDate is not { } date || date <= Today) return Result.Failure("Choose a new closing date in the future.");

        v.ClosingDate = date;
        v.ClosedAt = null;
        v.RecordStep(VacancyAction.Reopened, VacancyStatus.Published, scope.UserId, scope.UserName,
            $"New closing date {date:dd MMM yyyy}", DateTime.UtcNow);
        return await SaveAsync(ct);
    }

    public async Task<Result> ArchiveAsync(int id, string? reason, CancellationToken ct = default)
    {
        var (v, error) = await LoadForManagerAsync(id, VacancyWorkflow.CanArchive, "Only draft or closed vacancies can be archived.", ct);
        if (v is null) return Result.Failure(error!);

        v.RecordStep(VacancyAction.Archived, VacancyStatus.Archived, scope.UserId, scope.UserName, Clean(reason), DateTime.UtcNow);
        return await SaveAsync(ct);
    }

    // ===================================================================== Automatic closing (system)

    /// <summary>
    /// Closes every published vacancy whose closing date is before <paramref name="today"/>.
    /// Run regularly by the background worker in the web app. Returns how many were closed.
    /// The closing day itself still counts: a vacancy closing on 30 June accepts applications all of 30 June.
    /// </summary>
    public async Task<int> CloseExpiredAsync(DateOnly today, CancellationToken ct = default)
    {
        var expired = await vacancies.GetExpiredPublishedAsync(today, ct);
        if (expired.Count == 0) return 0;

        var now = DateTime.UtcNow;
        foreach (var v in expired)
        {
            v.ClosedAt = now;
            v.RecordStep(VacancyAction.AutoClosed, VacancyStatus.Closed, null, "System", null, now);
        }

        try { await unitOfWork.SaveChangesAsync(ct); }
        catch (ConcurrencyConflictException) { return 0; } // someone changed one at the same moment; the next run will retry

        foreach (var v in expired)
            await mailer.ToUserAsync(v.RecruiterUserId, $"{v.VacancyNumber} has closed",
                $"The closing date for <b>{WorkflowMailer.Enc(v.JobTitle)}</b> has passed, so it no longer accepts applications.",
                links.Vacancy(v.Id), $"Open vacancy {v.VacancyNumber}", ct);
        return expired.Count;
    }

    // ===================================================================== Helpers

    /// <summary>Checks a new vacancy may be created from this request: Recruitment Officer, request visible and approved, no vacancy yet.</summary>
    private async Task<(RecruitmentRequest? Request, string? Error)> LoadRequestForNewVacancyAsync(int requestId, CancellationToken ct)
    {
        if (!IsRecruiter && !_system) return (null, "Only a Recruitment Officer can create vacancies.");

        var request = await requests.GetByIdAsync(requestId, ct);
        if (request is null || (!_system && !AccessScope.CanSee(await scope.VisibilityAsync(ct), request.DepartmentId, request.RequestedByUserId)))
            return (null, "Recruitment request not found.");
        if (request.Status != RecruitmentRequestStatus.Approved)
            return (null, "A vacancy can only be created from a fully approved recruitment request.");
        if (await vacancies.FindForRequestAsync(requestId, ct) is { } existing)
            return (null, $"Vacancy {existing.Number} already exists for this request.");
        return (request, null);
    }

    /// <summary>Loads a vacancy for a close/reopen/archive action by a Recruitment Officer or HR Manager.</summary>
    private async Task<(Vacancy? Vacancy, string? Error)> LoadForManagerAsync(int id, Func<VacancyStatus, bool> allowed, string notAllowed, CancellationToken ct)
    {
        if (!IsManager) return (null, "Only a Recruitment Officer or HR Manager can do this.");
        var v = await vacancies.GetWithDetailsAsync(id, ct);
        if (v is null) return (null, "Vacancy not found.");
        return allowed(v.Status) ? (v, null) : (null, notAllowed);
    }

    /// <summary>Who sent the vacancy for approval most recently (they may not approve it themselves).</summary>
    private static string? LastSubmitter(Vacancy v) =>
        v.Actions.Where(a => a.Action == VacancyAction.Submitted).OrderBy(a => a.ActionAt).ThenBy(a => a.Id).LastOrDefault()?.ActorUserId;

    private static void FillReadOnlyFields(VacancyFormDto form, RecruitmentRequest request, Department? dept)
    {
        form.RequestNumber = request.RequestNumber;
        form.DepartmentId = request.DepartmentId;
        form.DepartmentName = dept?.Name;
        form.NumberOfPositions = request.NumberOfPositions;
        form.EmploymentType = request.EmploymentType;
    }

    private static void Normalize(VacancyFormDto form)
    {
        form.JobTitle = form.JobTitle.Trim();
        form.JobDescription = form.JobDescription.Trim();
        form.FieldOfStudy = Clean(form.FieldOfStudy);
        form.QualificationNotes = Clean(form.QualificationNotes);
        form.ExperienceNotes = Clean(form.ExperienceNotes);
        form.ReportingManagerUserId = Clean(form.ReportingManagerUserId);
        form.OwnerUserId = Clean(form.OwnerUserId);
    }

    private async Task<List<string>> ValidateAsync(VacancyFormDto form, int departmentId, CancellationToken ct)
    {
        var errors = new List<string>();

        if (form.ClosingDate is not { } closing || closing <= Today)
            errors.Add("The closing date must be after today.");


        if (form.UnitId is int unitId && !await units.AnyAsync(u => u.Id == unitId && u.DepartmentId == departmentId && u.IsActive, ct))
            errors.Add("The selected unit is not an active unit of this department.");
        if (form.SiteId is not int siteId || !await sites.AnyAsync(s => s.Id == siteId && s.IsActive, ct))
            errors.Add("Choose an active site.");
        if (form.ReportingManagerUserId is { } managerId && !await users.IsActiveStaffAsync(managerId, ct))
            errors.Add("The reporting manager must be an active GREL staff member.");
        if (form.OwnerUserId is not { } ownerId || !await users.IsActiveUserInRoleAsync(ownerId, Roles.RecruitmentOfficer, ct))
            errors.Add("The vacancy owner must be an active Recruitment Officer.");

        foreach (var (label, text) in new[]
                 {
                     ("essential skills", form.EssentialSkills), ("desirable skills", form.DesirableSkills),
                     ("essential certifications", form.EssentialCertifications), ("desirable certifications", form.DesirableCertifications)
                 })
        {
            var items = SplitLines(text);
            if (items.Count > MaxListItems) errors.Add($"List at most {MaxListItems} {label}.");
            if (items.Any(i => i.Length > MaxItemLength)) errors.Add($"Each of the {label} must be {MaxItemLength} characters or fewer.");
        }

        // Phase 15: knockout questions are longer sentences, and a short list keeps the apply page usable.
        var questions = SplitLines(form.KnockoutQuestions);
        if (questions.Count > MaxKnockoutQuestions) errors.Add($"Ask at most {MaxKnockoutQuestions} knockout questions.");
        if (questions.Any(q => q.Length is < 10 or > MaxQuestionLength))
            errors.Add($"Each knockout question must be 10 to {MaxQuestionLength} characters, written so that \"Yes\" is the answer you need.");

        return errors;
    }

    private static void Apply(VacancyFormDto form, Vacancy v)
    {
        v.JobTitle = form.JobTitle;
        v.UnitId = form.UnitId;
        v.SiteId = form.SiteId!.Value;
        v.ReportingManagerUserId = form.ReportingManagerUserId;
        v.RecruiterUserId = form.OwnerUserId!;
        v.VacancyType = form.VacancyType!.Value;
        v.JobDescription = form.JobDescription;
        v.MinimumEducation = form.MinimumEducation!.Value;
        v.FieldOfStudy = form.FieldOfStudy;
        v.QualificationNotes = form.QualificationNotes;
        v.MinYearsExperience = form.MinYearsExperience;
        v.ExperienceNotes = form.ExperienceNotes;
        // docs/37 CR1: the salary range is no longer on the form; earlier values are kept as they are, hidden.
        v.ClosingDate = form.ClosingDate!.Value;

        // Replace the requirement lists as a whole. If something is listed as both essential and
        // desirable, it counts as essential.
        v.Requirements.Clear();
        AddRequirements(v, RequirementType.Skill, form.EssentialSkills, form.DesirableSkills);
        AddRequirements(v, RequirementType.Certification, form.EssentialCertifications, form.DesirableCertifications);

        // Phase 15: knockout questions, replaced as a set. Applications keep their own copy of what was asked.
        v.KnockoutQuestions.Clear();
        foreach (var q in SplitLines(form.KnockoutQuestions))
            v.KnockoutQuestions.Add(new VacancyKnockoutQuestion { Text = q });
    }

    private static void AddRequirements(Vacancy v, RequirementType type, string? essential, string? desirable)
    {
        var essentialItems = SplitLines(essential);
        foreach (var name in essentialItems)
            v.Requirements.Add(new VacancyRequirement { Type = type, Name = name, IsEssential = true });
        foreach (var name in SplitLines(desirable).Where(d => !essentialItems.Contains(d, StringComparer.OrdinalIgnoreCase)))
            v.Requirements.Add(new VacancyRequirement { Type = type, Name = name, IsEssential = false });
    }

    /// <summary>"Excel\n  excel \n\nFirst aid" → ["Excel", "First aid"]: trimmed, blanks and duplicates removed (bullet characters too).</summary>
    private static List<string> SplitLines(string? text) =>
        (text ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('-', '*', '•').Trim())
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string Lines(Vacancy v, RequirementType type, bool essential) =>
        string.Join("\n", v.Requirements.Where(r => r.Type == type && r.IsEssential == essential).OrderBy(r => r.Id).Select(r => r.Name));

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private const int JobDescriptionMaxLength = 8000;

    private static string? Truncate(string? text, int max) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= max ? text : text[..max];

    private Task<Result> SaveAsync(CancellationToken ct) => unitOfWork.TrySaveAsync(ConflictMessage, ct);
}
