namespace Grsms.Domain.Settings;

/// <summary>How a setting is entered and checked.</summary>
public enum SettingKind { Text, MultiLine, Number, Switch, Email, Secret }

/// <summary>One setting on the System settings screen.</summary>
/// <param name="Key">Stored key, and the same name as the server-configuration key it overrides (e.g. "Email:SmtpHost").</param>
/// <param name="Default">Used when neither the screen nor the server configuration sets it.</param>
public record SettingDefinition(string Key, string Group, string Label, string Help, SettingKind Kind, string? Default = null,
    int Min = 0, int Max = int.MaxValue, int MaxLength = 300);

/// <summary>
/// Phase 16: every setting a Super Admin can change on the System settings screen (an Admin sees them read-only).
///
/// A setting saved on the screen wins; an empty one falls back to the server configuration (appsettings.json,
/// environment variables, e.g. <c>Email__SmtpHost</c>), then to <see cref="SettingDefinition.Default"/>. So GREL IT can
/// keep configuring the server as before (docs/06-configuration.md), and the Super Admin can change things later
/// without IT. Settings that need a restart or a file on the server (database, keys, folders) are deliberately NOT here.
/// </summary>
public static class SettingCatalogue
{
    public const string Organisation = "Organisation and email wording";
    public const string Smtp = "Email server (SMTP)";
    public const string Microsoft365 = "Microsoft 365 sign-in";
    public const string Workflow = "Recruitment workflow";

    // Keys used in code
    public const string OrganisationName = "Organisation:Name";
    public const string EmailGreeting = "Email:Greeting";
    public const string EmailSignature = "Email:Signature";
    public const string FromAddress = "Email:FromAddress";
    public const string FromName = "Email:FromName";
    public const string SmtpHost = "Email:SmtpHost";
    public const string SmtpPort = "Email:SmtpPort";
    public const string SmtpSsl = "Email:EnableSsl";
    public const string SmtpUser = "Email:UserName";
    public const string SmtpPassword = "Email:Password";
    public const string AzureTenant = "AzureAd:TenantId";
    public const string AzureClient = "AzureAd:ClientId";
    public const string AzureSecret = "AzureAd:ClientSecret";

    // 22 Nov 2026 (docs/41, H2): two-step sign-in
    public const string SignInSecurity = "Sign-in security";
    public const string RequireTwoStep = "Security:RequireTwoStepForPrivileged";
    public const string VacancyClosingDays = "Workflow:VacancyClosingDays";
    public const string OfferReplyMaxDays = "Workflow:OfferReplyMaxDays";

    /// <summary>13 November 2026 (docs/26 Phase 24, docs/35 Wave 1): the offer drafted automatically when a hire is approved.</summary>
    public const string OfferDefaultReplyDays = "Offers:DefaultReplyDays";
    public const string OfferDefaultTerms = "Offers:DefaultTerms";
    public const string ApprovalWaitingDays = "Reminders:ApprovalWaitingDays";
    public const string DefaultKnockoutQuestions = "Workflow:DefaultKnockoutQuestions";
    public const string AllowSelfRegistration = "Accounts:AllowSelfRegistration";
    public const string OnboardingDocumentDays = "Onboarding:DocumentDeadlineWorkingDays";

    /// <summary>12 November 2026 (docs/35, approved 9 Nov in docs/26): interview quorum for newly scheduled sessions.</summary>
    public const string InterviewQuorum = "Interviews:EnforceQuorum";

    /// <summary>12 November 2026 (docs/35 R1): targets for each workflow step, in working days (Monday to Friday), for the Workflow targets report.</summary>
    public const string Targets = "Workflow targets (working days)";
    public const string TargetHodReview = "Targets:HodReviewDays";
    public const string TargetHrApproval = "Targets:HrApprovalDays";
    public const string TargetMdApproval = "Targets:MdApprovalDays";
    public const string TargetVacancyApproval = "Targets:VacancyApprovalDays";
    public const string TargetAdvertReview = "Targets:AdvertReviewDays";
    public const string TargetOfferAnswer = "Targets:OfferAnswerDays";
    public const string TargetDocumentVerification = "Targets:DocumentVerificationDays";

    /// <summary>
    /// 12 November 2026: the letterhead and signatory of the offer and appointment letters, edited on Administration →
    /// Letterhead &amp; signature (not on the System settings screen). The signature image is in <see cref="LetterSignatureGroup"/>,
    /// a group of its own so saving the text fields never clears it.
    /// </summary>
    public const string Letters = "Letterhead and signature";
    public const string LetterSignatureGroup = "Letter signature image";
    public const string LetterCompany = "Letters:CompanyName";
    public const string LetterDepartment = "Letters:Department";
    public const string LetterAddress = "Letters:Address";
    public const string LetterPhone = "Letters:Phone";
    public const string LetterEmail = "Letters:Email";
    public const string LetterWebsite = "Letters:Website";
    public const string LetterSignatoryName = "Letters:SignatoryName";
    public const string LetterSignatoryTitle = "Letters:SignatoryTitle";
    public const string LetterSignatureFile = "Letters:SignatureFile";

    /// <summary>
    /// 13 November 2026 (docs/36): the AI service, edited on Administration → AI settings &amp; usage. Everything is off until the
    /// Super Admin switches AI on, chooses the provider and enters a key; each feature then has its own switch
    /// (<see cref="AiFeatureKey"/>, group <see cref="AiFeaturesGroup"/>).
    /// </summary>
    // ---------------------------------------------------------------- 17 Nov 2026: celebrations (birthdays and work anniversaries), HR's own page
    public const string CelebrationsGroup = "Celebrations";
    public const string CelebrateBirthdays = "Celebrations:Birthdays";
    public const string CelebrateAnniversaries = "Celebrations:Anniversaries";
    public const string CelebrationNotifications = "Celebrations:Notifications";
    public const string CelebrationEmails = "Celebrations:Emails";
    public const string CelebrationDepartmentOnly = "Celebrations:DepartmentOnly";
    public const string CelebrationMessages = "Celebrations:Messages";
    public const string CelebrationFromHourGmt = "Celebrations:FromHourGmt";

    // 30 Nov 2026 (UI clean-up): modules GREL does not use are switched off: hidden from every menu and page, data kept.
    public const string ModulesGroup = "Modules in use";
    public const string KnowledgeModule = "Modules:KnowledgeBase";
    public const string ExecutiveModule = "Modules:ExecutiveDashboard";

    // 1 Dec 2026 (GREL's rule): every NEW function gets a switch here, off until the Super Admin switches it on; only then
    // does it appear to the people who use it.
    public const string MovementsModule = "Modules:Movements";
    public const string MyTeamModule = "Modules:MyTeam";
    public const string UndoWithdrawalModule = "Modules:UndoWithdrawal";
    public const string SeparationsModule = "Modules:Separations";
    public const string LeaveModule = "Modules:Leave";
    public const string AutoAdvanceModule = "Modules:AutoAdvance";
    public const string BackgroundChecksModule = "Modules:BackgroundChecks";
    public const string EmployeeApiImportModule = "Modules:EmployeeApiImport"; // 2 Dec 2026: Employee API → Import into Employees
    public const string ImportCreatesDepartmentsModule = "Modules:ImportCreatesDepartments"; // 2 Dec 2026: imports add missing departments

    // 30 Nov 2026: the Employee API (Administration → Employee API): the endpoint that returns the employee list.
    public const string EmployeeApiGroup = "Employee API";
    public const string EmployeeApiUrl = "EmployeeApi:Url";
    public const string EmployeeApiTimeoutSeconds = "EmployeeApi:TimeoutSeconds";
    public const string EmployeeApiKey = "EmployeeApi:ApiKey";          // 2 Dec 2026 (secret)
    public const string EmployeeApiKeyHeader = "EmployeeApi:KeyHeader"; // 2 Dec 2026, default "Authorization"
    public const string EmployeeApiDefaultSite = "EmployeeApi:DefaultSite"; // 2 Dec 2026: for people the API sends without a site
    public const string EmployeeApiNewDepartmentDivision = "EmployeeApi:NewDepartmentDivision"; // 2 Dec 2026: division of departments an import creates

    public const string AiService = "AI service";
    public const string AiFeaturesGroup = "AI features";
    public const string AiEnabled = "Ai:Enabled";
    public const string AiProviderKey = "Ai:Provider";
    public const string AiApiKey = "Ai:ApiKey";
    public const string AiModel = "Ai:Model";
    public const string AiAzureEndpoint = "Ai:AzureEndpoint";
    public const string AiAzureApiVersion = "Ai:AzureApiVersion";
    public const string AiTimeoutSeconds = "Ai:TimeoutSeconds";
    public const string AiMonthlyBudgetUsd = "Ai:MonthlyBudgetUsd";
    public const string AiInputPrice = "Ai:InputPricePerMillionTokens";
    public const string AiOutputPrice = "Ai:OutputPricePerMillionTokens";
    public const string AiCallsPerMinute = "Ai:CallsPerUserPerMinute";
    public const string AiKeepPrompts = "Ai:KeepPrompts";

    /// <summary>The on/off switch of one AI feature, e.g. "Ai:Feature:JobDescription".</summary>
    public static string AiFeatureKey(Ai.AiFeature feature) => $"Ai:Feature:{feature}";

    /// <summary>The features that are built (and so have a switch); more are added as docs/36 §8 progresses.</summary>
    public static readonly IReadOnlyList<Ai.AiFeature> AiFeaturesBuilt = [Ai.AiFeature.JobDescription, Ai.AiFeature.Advert, Ai.AiFeature.InterviewQuestions, Ai.AiFeature.ExecutiveSummary,
        Ai.AiFeature.InterviewSummary, Ai.AiFeature.CvSummary, Ai.AiFeature.CvReading, Ai.AiFeature.OnboardingAssistant, Ai.AiFeature.KnowledgeAnswer, Ai.AiFeature.DocumentCheck, Ai.AiFeature.ProbationPlan,
        Ai.AiFeature.CvSummaryAuto, Ai.AiFeature.AtsAiDisagrees, Ai.AiFeature.CvScanReading, Ai.AiFeature.ShortlistSuggestion];

    /// <summary>Groups shown on their own page rather than on the System settings screen.</summary>
    public static readonly IReadOnlySet<string> OwnPageGroups = new HashSet<string> { Letters, LetterSignatureGroup, AiService, AiFeaturesGroup, CelebrationsGroup, EmployeeApiGroup };

    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        new(OrganisationName, Organisation, "Organisation name", "Used in email signatures and pages, e.g. \"Ghana Rubber Estates Limited\".",
            SettingKind.Text, "GREL", MaxLength: 150),
        new(EmailGreeting, Organisation, "Greeting at the top of every email", "{{Name}} is replaced by the person's name.",
            SettingKind.Text, "Dear {{Name}},", MaxLength: 150),
        new(EmailSignature, Organisation, "Signature at the bottom of every email", "Plain text; each line on its own line.",
            SettingKind.MultiLine, "GREL Recruitment & Selection Management System", MaxLength: 500),

        new(FromAddress, Smtp, "Sender address", "The address emails come from, e.g. recruitment@grel.example.", SettingKind.Email, "noreply@grsms.local", MaxLength: 256),
        new(FromName, Smtp, "Sender name", "Shown as the sender, e.g. \"GREL Recruitment\".", SettingKind.Text, "GREL Recruitment", MaxLength: 100),
        new(SmtpHost, Smtp, "SMTP server", "e.g. smtp.office365.com. Empty everywhere = emails are saved as files on the server instead of being sent.",
            SettingKind.Text, MaxLength: 200),
        new(SmtpPort, Smtp, "SMTP port", "Usually 587.", SettingKind.Number, "587", Min: 1, Max: 65535),
        new(SmtpSsl, Smtp, "Use an encrypted connection (STARTTLS / SSL)", "Leave on unless IT says otherwise.", SettingKind.Switch, "true"),
        new(SmtpUser, Smtp, "SMTP user name", "If the server needs a login.", SettingKind.Text, MaxLength: 256),
        new(SmtpPassword, Smtp, "SMTP password", "Stored encrypted. Leave empty to keep the current one.", SettingKind.Secret, MaxLength: 300),

        new(RequireTwoStep, SignInSecurity, "Require two-step sign-in for privileged staff",
            "Super Admins, Admins, HR Administrators, HR Managers and Recruitment Officers must confirm each password sign-in with a code from an authenticator app (Microsoft Authenticator, Google Authenticator …). Microsoft 365 sign-in uses Microsoft's own check. Off until the Super Admin switches it on (GRSMS is still being tested); turn it on before go-live.",
            SettingKind.Switch, "false"),
        new(AzureTenant, Microsoft365, "Directory (tenant) ID", "From the GRSMS app registration in Microsoft Entra.", SettingKind.Text, MaxLength: 100),
        new(AzureClient, Microsoft365, "Application (client) ID", "From the same app registration.", SettingKind.Text, MaxLength: 100),
        new(AzureSecret, Microsoft365, "Client secret", "Stored encrypted. Leave empty to keep the current one. Renew it in Entra before it expires.",
            SettingKind.Secret, MaxLength: 300),

        new(VacancyClosingDays, Workflow, "Advertising window for a new vacancy (days)",
            "The closing date suggested when a Recruitment Officer creates a vacancy.", SettingKind.Number, "14", Min: 1, Max: 120),
        new(OfferReplyMaxDays, Workflow, "Longest time a candidate may take to answer an offer (days)",
            "Offers can't be sent with a reply-by date later than this.", SettingKind.Number, "30", Min: 1, Max: 90),
        new(OfferDefaultReplyDays, Workflow, "Reply-by date suggested on an offer draft (days)",
            "Days from today; never later than the start date.", SettingKind.Number, "7", Min: 1, Max: 90),
        new(OfferDefaultTerms, Workflow, "Terms pre-filled on every offer draft",
            "Probation, benefits and other conditions printed in the offer letter. The Recruitment Officer can change them per offer.",
            SettingKind.MultiLine, "Probation: 6 months.\nBenefits: in line with GREL's conditions of service for this grade.", MaxLength: 8000),
        new(ApprovalWaitingDays, Workflow, "Remind approvers after (days)",
            "A request or vacancy waiting this long for a decision triggers a reminder, then one a week.", SettingKind.Number, "3", Min: 1, Max: 30),
        new(InterviewQuorum, Workflow, "Enforce interview quorum",
            "New sessions need at least 3 panel members including the Head of Department (or a delegate) and an HR Manager; scores can only be validated when that many took part (docs/35).",
            SettingKind.Switch, "true"),
        new(OnboardingDocumentDays, Workflow, "Time a new employee has to provide the onboarding documents (working days)",
            "Counted from the day the Recruitment Officer starts the onboarding, Monday to Friday.", SettingKind.Number, "10", Min: 1, Max: 60),
        new(DefaultKnockoutQuestions, Workflow, "Knockout questions suggested for every new vacancy",
            "One per line, worded so that Yes is the answer needed. The Recruitment Officer can change them per vacancy.",
            SettingKind.MultiLine, MaxLength: 3000),
        new(AllowSelfRegistration, Workflow, "Job seekers can create their own candidate account",
            "Off = the \"Create a candidate account\" page is closed and only accounts created on Users & roles exist (e.g. while a trial link is shared).",
            SettingKind.Switch, "true"),

        new(TargetHodReview, Targets, "Head of Department review of a request", "Working days from submission to the HOD's decision.", SettingKind.Number, "2", Min: 1, Max: 60),
        new(TargetHrApproval, Targets, "Recruitment Officer review of a request", "Working days the request waits for the Recruitment Officer review (or, for older requests, the HR Manager).", SettingKind.Number, "2", Min: 1, Max: 60),
        new(TargetMdApproval, Targets, "MD approval of a request", "Working days the request waits for the Managing Director.", SettingKind.Number, "3", Min: 1, Max: 60),
        new(TargetVacancyApproval, Targets, "Vacancy approval (earlier workflow)", "Only for vacancies submitted before 17 Nov 2026: working days they wait for the HR Manager. New vacancies are published by the Recruitment Officer.", SettingKind.Number, "2", Min: 1, Max: 60),
        new(TargetAdvertReview, Targets, "Advert review (earlier workflow)", "Only for adverts sent for review before 17 Nov 2026: working days they wait at each review. New adverts are published by the Recruitment Officer.", SettingKind.Number, "2", Min: 1, Max: 60),
        new(TargetOfferAnswer, Targets, "Candidate's answer to an offer", "Working days from sending the offer to the candidate's answer.", SettingKind.Number, "5", Min: 1, Max: 60),
        new(TargetDocumentVerification, Targets, "Verification of a new-hire document", "Working days from upload to the Recruitment Officer's decision.", SettingKind.Number, "3", Min: 1, Max: 60),

        new(LetterCompany, Letters, "Company name", "Printed next to the logo.", SettingKind.Text, "Ghana Rubber Estates Limited", MaxLength: 150),
        new(LetterDepartment, Letters, "Line under the name", "e.g. Human Resources Department.", SettingKind.Text, "Human Resources", MaxLength: 150),
        new(LetterAddress, Letters, "Postal address", "One line per line, e.g. P.O. Box 228, Takoradi, Ghana.", SettingKind.MultiLine, MaxLength: 400),
        new(LetterPhone, Letters, "Telephone", "e.g. +233 31 202 2700.", SettingKind.Text, MaxLength: 100),
        new(LetterEmail, Letters, "Email", "e.g. hr@grel.example.", SettingKind.Email, MaxLength: 256),
        new(LetterWebsite, Letters, "Website", "e.g. www.grel.example.", SettingKind.Text, MaxLength: 150),
        new(LetterSignatoryName, Letters, "Signatory's name", "Who signs the letters, e.g. Ama Mensah. Empty = the letters are signed \"Human Resources\".", SettingKind.Text, MaxLength: 150),
        new(LetterSignatoryTitle, Letters, "Signatory's title", "e.g. Human Resources Manager.", SettingKind.Text, MaxLength: 150),
        new(LetterSignatureFile, LetterSignatureGroup, "Signature image", "Stored file name of the uploaded signature.", SettingKind.Text, MaxLength: 300),

        new(KnowledgeModule, ModulesGroup, "Policies & procedures (knowledge base)", "Off = hidden from the menu, Home and Administration; the documents stay stored and come back when switched on.", SettingKind.Switch, "false"),
        new(ExecutiveModule, ModulesGroup, "Executive dashboard", "Off = hidden from the menu; the Reports stay. Its figures come back when switched on.", SettingKind.Switch, "false"),
        new(MovementsModule, ModulesGroup, "Movements (promotions, transfers, acting, renewals, demotions)",
            "Off = hidden from the menu, Home and employee records, and nobody can raise or approve one. Movements already approved still take effect on their date.", SettingKind.Switch, "false"),
        new(MyTeamModule, ModulesGroup, "My team (manager dashboard)", "Off = the My team page and its menu link are hidden from Heads of Department and line managers.", SettingKind.Switch, "false"),
        new(UndoWithdrawalModule, ModulesGroup, "Applicants can undo a withdrawal",
            "On = an applicant who withdrew can take it back until the vacancy closes. Off = a withdrawal is final.", SettingKind.Switch, "false"),
        new(SeparationsModule, ModulesGroup, "Separations (resignation, retirement, end of contract, dismissal, redundancy, death)",
            "Off = hidden from the menu, Home, Profile and employee records, and nobody can raise or approve one. Separations already approved still complete on their date.",
            SettingKind.Switch, "false"),
        new(LeaveModule, ModulesGroup, "Leave (requests, approvals, balances, calendar, public holidays)",
            "Off = My leave, Leave and Leave setup are hidden and nobody can apply or approve. The requests and balances are kept.", SettingKind.Switch, "false"),
        // 1 Dec 2026: an existing function GREL already uses, so it stays on until the Super Admin turns it off.
        new(BackgroundChecksModule, ModulesGroup, "Background checks (references, police, qualifications, medical)",
            "On = checks are opened when hiring starts and recorded on the hiring case; an offer can be sent while they are still pending, and only a failed check stops it. " +
            "Off = no Background checks tab, no checks are opened, and offers never wait for them. Checks already recorded are kept.", SettingKind.Switch, "true"),
        new(EmployeeApiImportModule, ModulesGroup, "Import employees from the Employee API",
            "On = Administration → Employee API shows \"Import into Employees\": people new to GRSMS are added (no email is sent) and the job details of staff already " +
            "in GRSMS are brought up to date (a new job history line). Off = the Employee API page is a preview only. Employees already imported stay.",
            SettingKind.Switch, "false"),
        new(ImportCreatesDepartmentsModule, ModulesGroup, "Employee imports create missing departments and sites",
            "On = when the Employee API import or a Data Hub file (Employees → Import) names a department or site GRSMS does not have, it is created " +
            "(name = departmentName / siteName, code = departmentId / siteId); a department goes in the division set on the Employee API page and HR then " +
            "sets its Head of Department. Off = such people are skipped until it is added by hand. Departments and sites already created stay.",
            SettingKind.Switch, "false"),
        new(AutoAdvanceModule, ModulesGroup, "Move stages on automatically",
            "On = a stage moves to the next by itself once everything it needs is in: an application is shortlisted when the Head of Department agrees with the recruiter's \"shortlist\"; " +
            "interview scores are validated when every panel member who took part has submitted (and quorum is met); an induction closes when every task is verified and the start date has come. " +
            "Rejections, the hiring decision and activation stay with people. Off = someone presses the button at each step.", SettingKind.Switch, "false"),

        new(CelebrateBirthdays, CelebrationsGroup, "Celebrate birthdays", "Show today's and upcoming birthdays (day and month only, never the year or age).", SettingKind.Switch, "true"),
        new(CelebrateAnniversaries, CelebrationsGroup, "Celebrate work anniversaries", "Years of service from the date joined (1, 2, … with 5, 10, 15 … highlighted).", SettingKind.Switch, "true"),
        new(CelebrationNotifications, CelebrationsGroup, "In-app notification each morning", "One notification to every member of staff on days with a celebration, and a greeting to the person celebrated.", SettingKind.Switch, "true"),
        new(CelebrationEmails, CelebrationsGroup, "Email announcement each morning", "One email to every member of staff on days with a celebration.", SettingKind.Switch, "false"),
        new(CelebrationDepartmentOnly, CelebrationsGroup, "Department only", "Announce a celebration to the person's own department only (off: the whole company).", SettingKind.Switch, "false"),
        new(CelebrationMessages, CelebrationsGroup, "Colleagues can leave messages", "Short messages under each celebration (HR can hide any message).", SettingKind.Switch, "true"),
        new(CelebrationFromHourGmt, CelebrationsGroup, "Send from (hour, GMT)", "The hour of the morning the announcements go out.", SettingKind.Number, "7", Min: 0, Max: 23),
        new(EmployeeApiUrl, EmployeeApiGroup, "Employee list URL", "The full address (http:// or https://) that returns the employee list as JSON, e.g. https://hr.grel.example/api/employees.",
            SettingKind.Text, MaxLength: 500),
        // 2 Dec 2026: the API refused GRSMS without a key (401 Unauthorized).
        new(EmployeeApiKey, EmployeeApiGroup, "API key",
            "The key or token GREL's employee API gave GRSMS. Stored encrypted and never shown again; leave empty to keep the current one.",
            SettingKind.Secret, MaxLength: 2000),
        new(EmployeeApiKeyHeader, EmployeeApiGroup, "Send the key in the header",
            "Usually Authorization: the key is then sent as \"Bearer <key>\" (paste the whole value, e.g. \"Basic …\", for another scheme). " +
            "Some APIs want another header, e.g. x-api-key: the key is then sent as it is. To send the key in the address instead, " +
            "write ? and the parameter name, e.g. ?api_key.", SettingKind.Text, "Authorization", MaxLength: 100),
        new(EmployeeApiDefaultSite, EmployeeApiGroup, "Default site for the import",
            "The GRSMS site given to people the API sends without a site when they are imported. HR can change it per person afterwards. Empty = they go to a site \"Site not set (Data Hub)\" " +
            "when Modules in use → \"Employee imports create missing departments and sites\" is on (created once), otherwise they are skipped.",
            SettingKind.Text, MaxLength: 150),
        new(EmployeeApiNewDepartmentDivision, EmployeeApiGroup, "Division for departments the import creates",
            "The GRSMS division a new department is put in when an import creates it (Modules in use → \"Employee imports create missing departments\"). " +
            "HR can move it afterwards in Administration → Departments.", SettingKind.Text, "Operations", MaxLength: 150),
        new(EmployeeApiTimeoutSeconds, EmployeeApiGroup, "Wait at most (seconds)", "After this the request is abandoned.", SettingKind.Number, "30", Min: 1, Max: 300),
        new(AiEnabled, AiService, "Use AI", "The main switch. Off = no AI anywhere, whatever the feature switches say.", SettingKind.Switch, "false"),
        new(AiProviderKey, AiService, "Provider", "Anthropic (Claude), OpenAI, Azure OpenAI or Google Gemini.", SettingKind.Text, "Anthropic", MaxLength: 30),
        new(AiApiKey, AiService, "API key", "The provider's key. Stored encrypted; never shown again.", SettingKind.Secret, MaxLength: 500),
        new(AiModel, AiService, "Model (or Azure deployment name)",
            "Anthropic: e.g. claude-sonnet-5-5. OpenAI: the model name from your account. Azure OpenAI: the deployment name. Google Gemini: copy the current model name from Google AI Studio (Google retires older models; its error message names the replacement).", SettingKind.Text, MaxLength: 100),
        new(AiAzureEndpoint, AiService, "Azure OpenAI endpoint", "Only for Azure OpenAI, e.g. https://grel-ai.openai.azure.com.", SettingKind.Text, MaxLength: 300),
        new(AiAzureApiVersion, AiService, "Azure OpenAI API version", "Only for Azure OpenAI.", SettingKind.Text, "2024-10-21", MaxLength: 30),
        new(AiTimeoutSeconds, AiService, "Wait at most (seconds)", "After this, the request is abandoned and the page says AI is unavailable.", SettingKind.Number, "60", Min: 5, Max: 300),
        new(AiMonthlyBudgetUsd, AiService, "Monthly budget (USD)", "AI stops for the rest of the month when the month's cost reaches this (needs the prices below). 0 = no limit.",
            SettingKind.Number, "50", Min: 0, Max: 100000),
        new(AiInputPrice, AiService, "Price per million input tokens (USD)", "From the provider's price list for the chosen model, e.g. 3. Empty = cost not worked out.", SettingKind.Text, MaxLength: 20),
        new(AiOutputPrice, AiService, "Price per million output tokens (USD)", "From the provider's price list, e.g. 15.", SettingKind.Text, MaxLength: 20),
        new(AiCallsPerMinute, AiService, "AI requests per person per minute", "Protects the budget from a stuck button or misuse.", SettingKind.Number, "20", Min: 1, Max: 600),
        new(AiKeepPrompts, AiService, "Keep prompts for troubleshooting",
            "Off (recommended) = the log records only counts and cost. On = what was sent is kept for 30 days (may include personal data).", SettingKind.Switch, "false"),
        .. Enum.GetValues<Ai.AiFeature>().Where(f => f != Ai.AiFeature.ConnectionTest).Select(f =>
            new SettingDefinition(AiFeatureKey(f), AiFeaturesGroup, Ai.AiFeatures.Label(f), Ai.AiFeatures.WhatIsSent(f), SettingKind.Switch, "false")),
    ];

    public static SettingDefinition? Find(string key) => All.FirstOrDefault(s => s.Key == key);
}
