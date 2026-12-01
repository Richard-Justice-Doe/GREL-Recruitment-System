using Grsms.Application.Onboarding;
using Grsms.Domain.Applications;
using Grsms.Domain.Hiring;
using Grsms.Domain.Onboarding;
using Grsms.Domain.Recruitment;
using Grsms.Domain.Security;
using Grsms.Domain.Vacancies;
using Grsms.Infrastructure.Persistence;
using Grsms.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Grsms.Tests;

/// <summary>
/// Appointment letters and onboarding (Module 9): starting only after an accepted offer, the default checklist and its
/// owners, the HR Manager's letter and the new employee's signature, who may tick which item, and completion.
/// </summary>
public class OnboardingServiceTests : OnboardingTestBase
{
    // ------------------------------------------------------------------ tests

    [Fact]
    public async Task Onboarding_starts_after_an_accepted_offer_with_the_default_checklist_and_owners()
    {
        var pending = await WithOfferAsync(_candidate2, "Kofi Boateng", OfferStatus.Sent);
        AsRecruiter();
        Assert.False((await Run(s => s.GetStartFormAsync(pending))).Succeeded);

        var app = await WithOfferAsync(_candidate, "Ama Mensah", OfferStatus.Accepted);
        As(_hod, Roles.HeadOfDepartment);
        Assert.False((await Run(s => s.GetStartFormAsync(app))).Succeeded); // HR only
        AsRecruiter();
        Assert.Single(await Run(s => s.ToStartAsync()));

        var form = (await Run(s => s.GetStartFormAsync(app))).Value!;
        Assert.Equal((Today.AddDays(20), _hod), (form.StartDate!.Value, form.ContactPersonUserId));
        form.ContactPersonUserId = _candidate; // the new employee cannot meet themselves
        Assert.False((await Run(s => s.StartAsync(form))).Succeeded);

        var id = await StartAsync(app);
        Assert.False((await Run(s => s.GetStartFormAsync(app))).Succeeded); // only once
        Assert.Empty(await Run(s => s.ToStartAsync()));

        var record = await Db(db => db.Onboardings.SingleAsync(o => o.Id == id));
        Assert.Matches(@"^ONB-\d{4}-0001$", record.Number);
        Assert.Equal((2, Apm, _hod, 2, 8500m), (record.DivisionId, record.DepartmentId, record.RequestingHodUserId, record.SiteId, record.MonthlySalary));

        var list = await TasksAsync(id);
        Assert.Equal(OnboardingWorkflow.DefaultChecklist.Count, list.Count);
        Assert.All(list.Where(t => t.Team == OnboardingTeam.HumanResources), t => Assert.Equal(_ro, t.AssignedToUserId));
        Assert.All(list.Where(t => t.Team == OnboardingTeam.Department), t => Assert.Equal(_hod, t.AssignedToUserId));
        Assert.All(list.Where(t => t.Team == OnboardingTeam.InformationTechnology), t => Assert.Equal(_itHod, t.AssignedToUserId));
        Assert.DoesNotContain(list, t => t.Team == OnboardingTeam.NewEmployee); // Phase 18: the new-hire documents replace these items
        Assert.Equal((OnboardingStatus.Draft, Today.AddDays(50)), (record.Status, record.ExpectedCompletionDate));
        var docs = await DocumentsAsync(id);
        Assert.Equal(23, docs.Count); // the 23 active default document types (not the old "School certificates")
        Assert.All(docs, d => Assert.Equal(EmployeeDocumentStatus.Pending, d.Status));
        Assert.Equal(14, docs.Count(d => !d.IsRequired)); // education (until ticked), family and expatriate documents
        Assert.Equal(Today.AddDays(18), list.First(t => t.Team == OnboardingTeam.InformationTechnology).DueDate); // start - 2

        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ithod@grel.test") && m.Contains("2 task(s) for you"));
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: hod@grel.test") && m.Contains("3 task(s) for you"));
        var history = await Db(db => db.ApplicationActions.Where(a => a.JobApplicationId == app).Select(a => a.Action).ToListAsync());
        Assert.Contains(ApplicationAction.OnboardingStarted, history);
    }

    [Fact]
    public async Task The_recruitment_officer_issues_the_letter_and_the_new_employee_signs_it_with_their_name()
    {
        var app = await WithOfferAsync(_candidate, "Ama Mensah", OfferStatus.Accepted);
        var id = await StartAsync(app);

        As(_candidate, Roles.Candidate);
        Assert.False((await Run(s => s.GetMyAppointmentAsync(app)))!.LetterReady);
        Assert.False((await Run(s => s.SignLetterAsync(app, "Ama Mensah"))).Succeeded); // nothing to sign yet

        AsHrManager();
        Assert.False((await Run(s => s.IssueLetterAsync(id, "Probation: 6 months. Hours: 8:00 to 17:00."))).Succeeded); // Phase 27: the RO only
        AsRecruiter();
        Assert.False((await Run(s => s.IssueLetterAsync(id, "Too short"))).Succeeded);
        Assert.True((await Run(s => s.IssueLetterAsync(id, "Probation: 6 months. Hours: 8:00 to 17:00."))).Succeeded);
        Assert.True((await Run(s => s.IssueLetterAsync(id, "Probation: 6 months. Hours: 7:30 to 16:30, revised."))).Succeeded);
        var record = await Db(db => db.Onboardings.SingleAsync(o => o.Id == id));
        Assert.Matches(@"^APT-\d{4}-0001$", record.LetterNumber); // a revision keeps the number
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ama@mail.test") && m.Contains("revised appointment letter"));

        As(_candidate2, Roles.Candidate);
        Assert.Null(await Run(s => s.GetMyAppointmentAsync(app)));
        Assert.False((await Run(s => s.SignLetterAsync(app, "Ama Mensah"))).Succeeded);

        As(_candidate, Roles.Candidate);
        var mine = (await Run(s => s.GetMyAppointmentAsync(app)))!;
        Assert.True(mine.CanSign);
        Assert.Contains("7:30", mine.LetterTerms);
        Assert.Empty(mine.ToBring);
        Assert.Equal(OnboardingStatus.AwaitingEmployeeSubmission, (await RecordAsync(id)).Status);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ama@mail.test") && m.Contains("Your appointment letter"));
        Assert.False((await Run(s => s.SignLetterAsync(app, "A. Mensah"))).Succeeded);
        Assert.True((await Run(s => s.SignLetterAsync(app, "  ama   MENSAH "))).Succeeded);
        Assert.False((await Run(s => s.SignLetterAsync(app, "Ama Mensah"))).Succeeded); // once

        record = await Db(db => db.Onboardings.SingleAsync(o => o.Id == id));
        Assert.NotNull(record.LetterAcknowledgedAt);
        Assert.Equal("10.0.0.1", record.LetterAcknowledgedIp);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ro@grel.test") && m.Contains("signed"));

        // A signed letter is final: no revision, and the start date it states is fixed.
        AsRecruiter();
        Assert.False((await Run(s => s.IssueLetterAsync(id, "Probation: 3 months, a later change."))).Succeeded);
        Assert.False((await Run(s => s.UpdateFirstDayAsync(id, Today.AddDays(25), null, "HR office, Abura", null, null, null))).Succeeded);
        Assert.True((await Run(s => s.UpdateFirstDayAsync(id, null, new TimeOnly(9, 0), "Main gate, Abura", _hod, null, "GREL-0457"))).Succeeded);
    }

    [Fact]
    public async Task Each_checklist_item_is_ticked_by_its_owner_the_hod_or_hr()
    {
        var app = await WithOfferAsync(_candidate, "Ama Mensah", OfferStatus.Accepted, start: Today);
        var id = await StartAsync(app, Today);
        var list = await TasksAsync(id);
        var itTask = list.First(t => t.Team == OnboardingTeam.InformationTechnology);
        var hrTask = list.First(t => t.Team == OnboardingTeam.HumanResources);
        var deptTask = list.First(t => t.Team == OnboardingTeam.Department);

        // Someone with no part in it sees nothing and can tick nothing.
        As(_staff, Roles.Employee);
        Assert.Null(await Run(s => s.GetAsync(id)));
        Assert.False((await Run(s => s.UpdateTaskAsync(itTask.Id, OnboardingTaskStatus.Done, null))).Succeeded);

        // The Head of IT sees the onboarding and their tasks, and can tick only those.
        As(_itHod, Roles.HeadOfDepartment);
        Assert.NotNull(await Run(s => s.GetAsync(id)));
        Assert.Equal(2, (await Run(s => s.MyTasksAsync())).Count);
        Assert.False((await Run(s => s.UpdateTaskAsync(hrTask.Id, OnboardingTaskStatus.Done, null))).Succeeded);
        Assert.False((await Run(s => s.UpdateTaskAsync(itTask.Id, OnboardingTaskStatus.NotNeeded, null))).Succeeded); // reason needed
        Assert.True((await Run(s => s.UpdateTaskAsync(itTask.Id, OnboardingTaskStatus.Done, "Account ama.mensah@grel.example"))).Succeeded);
        Assert.Single(await Run(s => s.MyTasksAsync()));

        // The department's HOD ticks department items.
        As(_hod, Roles.HeadOfDepartment);
        Assert.True((await Run(s => s.UpdateTaskAsync(deptTask.Id, OnboardingTaskStatus.Done, null))).Succeeded);
        Assert.False((await Run(s => s.CompleteInductionAsync(id))).Succeeded); // HR closes the induction
        Assert.Null((await Run(s => s.GetAsync(id)))!.Documents);              // a HOD never sees the personal documents
    }

    [Fact]
    public async Task The_full_workflow_runs_from_start_to_an_active_staff_account_without_hr_approval()
    {
        var (id, app) = await SubmittedAsync(Today);
        Assert.Equal(OnboardingStatus.AwaitingDocumentVerification, (await RecordAsync(id)).Status);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ro@grel.test") && m.Contains("requirements submitted"));
        var started = await RecordAsync(id);
        Assert.Equal(OnboardingWorkflow.AddWorkingDays(Today, OnboardingWorkflow.DocumentDeadlineWorkingDays), started.DocumentsDueDate);
        Assert.NotNull(await Db(db => db.PersonnelFiles.SingleOrDefaultAsync(f => f.EmployeeUserId == _candidate))); // provisional file

        // Nobody can activate before every required document is verified.
        AsRecruiter();
        Assert.False((await Run(s => s.ActivateAsync(id, "GREL-0457"))).Succeeded);
        Assert.False((await Run(s => s.CompleteInductionAsync(id))).Succeeded);
        Assert.False((await Run(s => s.GetAsync(id)))!.CanActivate);

        // Verified → "Ready for activation" by itself; the RO is told.
        await VerifyAllAsync(id);
        Assert.Equal(OnboardingStatus.AwaitingActivation, (await RecordAsync(id)).Status);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ama@mail.test") && m.Contains("documents are complete")); // the RO verified it, so is not emailed

        // The HOD cannot activate; the HR Manager could (onboarding.complete). The RO activates here, ticking two induction areas.
        As(_hod, Roles.HeadOfDepartment);
        Assert.False((await Run(s => s.ActivateAsync(id, "GREL-0457"))).Succeeded);
        AsHrManager();
        var page = (await Run(s => s.GetAsync(id)))!;
        Assert.True(page.CanActivate);
        Assert.False(page.CanManage); // view only otherwise
        AsRecruiter();
        Assert.False((await Run(s => s.ActivateAsync(id, null))).Succeeded); // the staff number is needed
        Assert.True((await Run(s => s.ActivateAsync(id, "grel-0457", areas: [InductionArea.Security, InductionArea.CorporateIt]))).Succeeded);
        var active = await RecordAsync(id);
        Assert.Equal((OnboardingStatus.AwaitingDepartmentalInduction, "GREL-0457"), (active.Status, active.EmployeeNumber));
        var account = await Db(db => db.Users.SingleAsync(u => u.Id == _candidate));
        Assert.Equal(("GREL-0457", (int?)Apm, false), (account.StaffNumber, account.DepartmentId, account.IsCandidate));
        var roles = await Db(db => (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == _candidate select r.Name).ToListAsync());
        Assert.Equal([Roles.Employee], roles);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ama@mail.test") && m.Contains("staff account is active"));
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ithod@grel.test") && m.Contains("induction can begin"));
        Assert.NotNull(await Db(db => db.ProbationRecords.SingleOrDefaultAsync(p => p.OnboardingRecordId == id))); // probation started
        var tasks = await TasksAsync(id);
        Assert.Contains(tasks, t => t.Area == InductionArea.Security && t.Title == "Access card");
        Assert.DoesNotContain(tasks, t => t.Area == InductionArea.HealthAndSafety);

        // Induction after activation: every task done → closed → Completed.
        Assert.Contains("still to do", (await Run(s => s.GetAsync(id)))!.InductionBlockedReason);
        foreach (var t in tasks.Where(t => t.Status == OnboardingTaskStatus.Open))
            Assert.True((await Run(s => s.UpdateTaskAsync(t.Id, OnboardingTaskStatus.Done, null))).Succeeded);
        Assert.True((await Run(s => s.CompleteInductionAsync(id))).Succeeded);
        var done = await RecordAsync(id);
        Assert.Equal(OnboardingStatus.Completed, done.Status);
        Assert.NotNull(done.CompletedAt);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: hod@grel.test") && m.Contains("completed"));

        // The history has every step, and the finished onboarding is closed.
        Assert.Equal(
            [OnboardingAction.Started, OnboardingAction.LetterIssued, OnboardingAction.Submitted, OnboardingAction.DocumentsVerified,
             OnboardingAction.Activated, OnboardingAction.InductionCompleted],
            (await Run(s => s.GetAsync(id)))!.History.Select(h => h.Action));
        var itTask = (await TasksAsync(id)).First(t => t.Team == OnboardingTeam.InformationTechnology);
        Assert.False((await Run(s => s.UpdateTaskAsync(itTask.Id, OnboardingTaskStatus.Open, null))).Succeeded);
        As(_itHod, Roles.HeadOfDepartment);
        Assert.Empty(await Run(s => s.MyTasksAsync()));
    }

    [Fact]
    public async Task With_stages_moving_on_automatically_the_last_induction_task_closes_the_induction_from_the_start_date()
    {
        using (var scope = _db.NewScope())
            await scope.ServiceProvider.GetRequiredService<Grsms.Application.Settings.ISettingsStore>()
                .SaveAsync(new Dictionary<string, string?> { [Grsms.Domain.Settings.SettingCatalogue.AutoAdvanceModule] = "true" });

        var (id, _) = await SubmittedAsync(Today);
        await VerifyAllAsync(id);
        AsRecruiter();
        Assert.True((await Run(s => s.ActivateAsync(id, "GREL-0458", areas: [InductionArea.Security]))).Succeeded);
        var open = (await TasksAsync(id)).Where(t => t.Status == OnboardingTaskStatus.Open).ToList();
        Assert.True(open.Count > 1);
        foreach (var t in open.SkipLast(1))
            Assert.True((await Run(s => s.UpdateTaskAsync(t.Id, OnboardingTaskStatus.Done, null))).Succeeded);
        Assert.Equal(OnboardingStatus.AwaitingDepartmentalInduction, (await RecordAsync(id)).Status); // one still to do

        // The last one (ticked by HR, so verified at once) closes the induction with no one pressing the button.
        Assert.True((await Run(s => s.UpdateTaskAsync(open[^1].Id, OnboardingTaskStatus.Done, null))).Succeeded);
        var done = await RecordAsync(id);
        Assert.Equal(OnboardingStatus.Completed, done.Status);
        Assert.NotNull(done.CompletedAt);
        var last = (await Run(s => s.GetAsync(id)))!.History.Last();
        Assert.Equal((OnboardingAction.InductionCompleted, "GRSMS"), (last.Action, last.ActorName));
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: hod@grel.test") && m.Contains("completed"));
        Assert.Equal(0, await Run(s => s.RunAutoCloseInductionsAsync()));
    }

    [Fact]
    public async Task The_hr_manager_only_views_and_the_ro_can_ask_for_a_correction()
    {
        var (id, app) = await SubmittedAsync();

        // The HR Manager sees everything but manages nothing.
        AsHrManager();
        var page = (await Run(s => s.GetAsync(id)))!;
        Assert.NotNull(page.Documents);
        Assert.False(page.CanManage || page.CanIssueLetter || page.CanRequestCorrection || page.CanSetRequirements);
        Assert.False((await Run(s => s.RequestCorrectionAsync(id, "Please add your second bank account."))).Succeeded);
        Assert.False((await Run(s => s.CancelAsync(id, "Did not report on the first day."))).Succeeded);
        Assert.Empty(await Run(s => s.ToStartAsync()));

        // The RO asks for a correction: the onboarding waits for the new employee until they confirm it.
        AsRecruiter();
        Assert.False((await Run(s => s.RequestCorrectionAsync(id, null))).Succeeded);
        Assert.True((await Run(s => s.RequestCorrectionAsync(id, "Please add your second bank account."))).Succeeded);
        Assert.Equal(OnboardingStatus.AwaitingEmployeeSubmission, (await RecordAsync(id)).Status);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ama@mail.test") && m.Contains("needs a correction"));
        As(_candidate2, Roles.Candidate);
        Assert.False((await Run(s => s.ConfirmCorrectionAsync(id))).Succeeded);
        As(_candidate, Roles.Candidate);
        Assert.True((await Run(s => s.ConfirmCorrectionAsync(id))).Succeeded);
        Assert.False((await Run(s => s.ConfirmCorrectionAsync(id))).Succeeded); // once
        var record = await RecordAsync(id);
        Assert.Equal((OnboardingStatus.AwaitingDocumentVerification, (DateTime?)null), (record.Status, record.CorrectionRequestedAt));
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: ro@grel.test") && m.Contains("correction made"));
    }

    [Fact]
    public async Task Hr_reshapes_the_checklist_moving_the_start_date_moves_open_items_and_cancelling_needs_a_reason()
    {
        var app = await WithOfferAsync(_candidate, "Ama Mensah", OfferStatus.Accepted);
        var id = await StartAsync(app);
        var itTask = (await TasksAsync(id)).First(t => t.Team == OnboardingTeam.InformationTechnology);

        AsRecruiter();
        Assert.False((await Run(s => s.AssignTaskAsync(itTask.Id, _candidate, null))).Succeeded); // not the new employee
        Assert.True((await Run(s => s.AssignTaskAsync(itTask.Id, _staff, Today.AddDays(15)))).Succeeded);
        Assert.Contains(_db.SentEmails(), m => m.Contains("To: clerk@grel.test") && m.Contains("a task for you"));
        As(_staff, Roles.Employee);
        Assert.NotNull(await Run(s => s.GetAsync(id))); // a task gives access

        AsRecruiter();
        Assert.True((await Run(s => s.AddTaskAsync(id, OnboardingTeam.Department, "Safety briefing at the APM factory", Today.AddDays(21), _hod))).Succeeded);
        var added = (await TasksAsync(id)).Last();
        Assert.Equal(("Safety briefing at the APM factory", _hod), (added.Title, added.AssignedToUserId));
        Assert.True((await Run(s => s.RemoveTaskAsync(added.Id))).Succeeded);
        Assert.Equal(OnboardingWorkflow.DefaultChecklist.Count, (await TasksAsync(id)).Count);

        // Starting a week later moves every open item a week later.
        Assert.True((await Run(s => s.UpdateFirstDayAsync(id, Today.AddDays(27), new TimeOnly(7, 30), "HR office, Abura", _hod, "Bring safety boots.", null))).Succeeded);
        Assert.Equal(Today.AddDays(22), (await TasksAsync(id)).First(t => t.Id == itTask.Id).DueDate);

        Assert.False((await Run(s => s.CancelAsync(id, null))).Succeeded);
        Assert.True((await Run(s => s.CancelAsync(id, "Did not report on the first day."))).Succeeded);
        As(_candidate, Roles.Candidate);
        Assert.Null(await Run(s => s.GetMyAppointmentAsync(app)));
    }

    [Fact]
    public async Task The_onboarding_page_loads_with_a_fixed_number_of_queries()
    {
        // Codebase audit P1: the page ran 71 queries (the files of each document queried twice, the progress built three times); now 16.
        var (id, _) = await SubmittedAsync();
        AsRecruiter();
        int queries;
        using (var counter = QueryCounter.Start())
        {
            var page = await Run(s => s.GetAsync(id));
            Assert.Equal(23, page!.Documents!.Documents.Count);
            queries = counter.Count;
        }
        Assert.True(queries <= 20, $"The onboarding page ran {queries} queries.");
    }

    [Fact]
    public async Task Onboarding_work_waiting_for_each_person_appears_on_their_to_dos()
    {
        // Usability U1: documents to verify (RO), ready to activate (RO and HR Manager), nothing for the HOD or the new employee.
        var (id, _) = await SubmittedAsync(Today);
        AsRecruiter();
        var work = await Run(s => s.MyWorkAsync());
        var verify = Assert.Single(work, w => w.OnboardingId == id);
        Assert.Equal(OnboardingWorkKind.VerifyDocuments, verify.Kind);
        Assert.True(verify.Count >= 9); // the 9 required documents (no bank letter since 11 Nov 2026)
        AsHrManager();
        Assert.Empty(await Run(s => s.MyWorkAsync())); // verifying is the RO's
        As(_hod, Roles.HeadOfDepartment);
        Assert.Empty(await Run(s => s.MyWorkAsync()));

        await VerifyAllAsync(id);
        AsHrManager();
        Assert.Equal(OnboardingWorkKind.Activate, Assert.Single(await Run(s => s.MyWorkAsync())).Kind);
        As(_candidate, Roles.Candidate);
        Assert.Empty(await Run(s => s.MyWorkAsync()));
    }

    private async Task<IReadOnlyList<Application.Applications.MyNextStepDto>> NextStepsAsync()
    {
        using var scope = _db.NewScope();
        return await scope.ServiceProvider.GetRequiredService<Application.Applications.MyNextStepService>().GetAsync();
    }

    [Fact]
    public async Task The_candidate_home_says_what_to_do_next()
    {
        // Usability U2: an offer to answer comes first; then the onboarding steps; nothing for other candidates.
        var offerApp = await WithOfferAsync(_candidate2, "Kofi Boateng", OfferStatus.Sent);
        As(_candidate2, Roles.Candidate);
        var first = (await NextStepsAsync())[0];
        Assert.Equal((Application.Applications.MyStepTarget.Offer, offerApp, true), (first.Target, first.ApplicationId, first.Urgent));

        var app = await WithOfferAsync(_candidate, "Ama Mensah", OfferStatus.Accepted);
        var id = await StartAsync(app);
        As(_candidate, Roles.Candidate);
        var steps = await NextStepsAsync();
        Assert.DoesNotContain(steps, s => s.Target == Application.Applications.MyStepTarget.Offer);
        Assert.Contains(steps, s => s.Target == Application.Applications.MyStepTarget.PersonalRecord);
        Assert.Contains(steps, s => s.Target == Application.Applications.MyStepTarget.Documents && s.Title.Contains("still needed"));

        AsRecruiter();
        Assert.True((await Run(s => s.IssueLetterAsync(id, "Probation: 6 months. Hours: 8:00 to 17:00."))).Succeeded);
        As(_candidate, Roles.Candidate);
        Assert.Equal(Application.Applications.MyStepTarget.Appointment, (await NextStepsAsync())[0].Target); // sign the letter first
    }

    /// <summary>17 Nov 2026: a cancelled onboarding (or induction) can be reopened, back to the stage it was in.</summary>
    [Fact]
    public async Task A_cancelled_onboarding_or_induction_can_be_reopened_with_a_reason()
    {
        // Cancelled while the documents were with the Recruitment Officer.
        var (id, _) = await SubmittedAsync();
        AsRecruiter();
        Assert.False((await Run(s => s.ReopenAsync(id, "Cancelled by mistake."))).Succeeded); // not cancelled
        Assert.True((await Run(s => s.CancelAsync(id, "Did not report on the first day."))).Succeeded);
        As(_hod, Roles.HeadOfDepartment);
        Assert.False((await Run(s => s.ReopenAsync(id, "Cancelled by mistake."))).Succeeded); // Recruitment Officer only
        AsRecruiter();
        Assert.Contains("reason", (await Run(s => s.ReopenAsync(id, " "))).Errors[0]);
        Assert.True((await Run(s => s.GetAsync(id)))!.CanReopen);
        Assert.True((await Run(s => s.ReopenAsync(id, "She reported a day late; cancelled by mistake."))).Succeeded);
        var o = await RecordAsync(id);
        Assert.Equal((OnboardingStatus.AwaitingDocumentVerification, (string?)null), (o.Status, o.CancelReason));
        var steps = await Db(db => db.OnboardingActions.Where(a => a.OnboardingRecordId == id).OrderBy(a => a.Id).Select(a => a.Action).ToListAsync());
        Assert.Equal(OnboardingAction.Reopened, steps.Last(a => a != OnboardingAction.Submitted));
        Assert.Contains(_db.SentEmails(), m => m.Contains("ama@mail.test") && m.Contains("reopened"));
        Assert.False((await Run(s => s.GetAsync(id)))!.CanReopen);
    }

    [Fact]
    public async Task An_induction_cancelled_after_activation_reopens_to_the_induction()
    {
        var id = await ReadyAsync();
        AsRecruiter();
        Assert.True((await Run(s => s.ActivateAsync(id, "GREL-0458"))).Succeeded);
        Assert.Equal(OnboardingStatus.AwaitingDepartmentalInduction, (await RecordAsync(id)).Status);
        Assert.True((await Run(s => s.CancelAsync(id, "Induction stopped: left on the second day."))).Succeeded);
        Assert.Equal(OnboardingStatus.Cancelled, (await RecordAsync(id)).Status);
        Assert.True((await Run(s => s.ReopenAsync(id, "Came back: induction to continue."))).Succeeded);
        Assert.Equal(OnboardingStatus.AwaitingDepartmentalInduction, (await RecordAsync(id)).Status);
    }
}
