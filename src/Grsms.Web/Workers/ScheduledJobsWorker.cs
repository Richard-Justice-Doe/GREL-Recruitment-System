using Grsms.Application.Adverts;
using Grsms.Application.Vacancies;

namespace Grsms.Web.Workers;

/// <summary>
/// Background job for date-driven changes. Each run:
///   1. closes published vacancies whose closing date has passed (Phase 3);
///   2. closes job adverts whose end date has passed or whose vacancy is no longer open, and publishes scheduled
///      adverts whose start date has arrived (Phase 4);
///   3. marks offers not answered by their reply-by date as expired (Phase 8).
/// Runs shortly after the application starts, then every "Vacancies:AutoCloseIntervalMinutes" (default 60).
/// Switch it off with "Vacancies:AutoClose" = false (the automated tests do this).
///
/// It runs with no signed-in user, so its history entries and audit rows are recorded as "System".
/// (Called VacancyAutoCloseWorker until 10 November 2026; the "Vacancies:AutoClose*" setting names are kept so existing
/// server configurations keep working.)
/// </summary>
public class ScheduledJobsWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<ScheduledJobsWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Vacancies:AutoClose", true))
        {
            logger.LogInformation("Automatic vacancy closing and advert scheduling are switched off (Vacancies:AutoClose = false).");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Vacancies:AutoCloseIntervalMinutes", 60)));

        // Short pause so the first run does not compete with application start-up.
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            // Reminders only from the morning (GMT), so nobody is messaged at night (also used by Movements and Leave below).
            var morning = config.GetValue("Reminders:Enabled", true) && DateTime.UtcNow.Hour >= config.GetValue("Reminders:FromHourGmt", 7);
            try
            {
                // A fresh scope per run = a fresh database context, like a separate web request.
                using var scope = scopes.CreateScope();
                var closed = await scope.ServiceProvider.GetRequiredService<VacancyService>().CloseExpiredAsync(today, stoppingToken);
                if (closed > 0) logger.LogInformation("Closed {Count} vacancies whose closing date had passed", closed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Never let one failure (e.g. database briefly unavailable) stop the job for good.
                logger.LogError(ex, "Automatic vacancy closing failed; will retry in {Interval}", interval);
            }

            try
            {
                using var scope = scopes.CreateScope();
                var (published, closedAdverts) = await scope.ServiceProvider.GetRequiredService<AdvertService>().RunScheduleAsync(today, stoppingToken);
                if (published + closedAdverts > 0)
                    logger.LogInformation("Adverts: {Published} published on their start date, {Closed} closed", published, closedAdverts);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Advert scheduling failed; will retry in {Interval}", interval);
            }

            try
            {
                // Phase 8: offers not answered by their reply-by date expire.
                using var scope = scopes.CreateScope();
                var expired = await scope.ServiceProvider.GetRequiredService<Application.Hiring.HiringService>().ExpireOffersAsync(today, stoppingToken);
                if (expired > 0) logger.LogInformation("Expired {Count} unanswered offers", expired);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Offer expiry failed; will retry in {Interval}", interval);
            }

            try
            {
                // Phase 31 (docs/43): approved movements take effect on their date; acting appointments end; reminders before they do.
                using var scope = scopes.CreateScope();
                var moved = await scope.ServiceProvider.GetRequiredService<Application.Employees.MovementService>().RunDailyAsync(today, stoppingToken, remind: morning);
                if (moved.Effected + moved.Ended + moved.Reminders > 0)
                    logger.LogInformation("Movements: {Effected} put into effect, {Ended} acting appointments ended, {Reminders} end reminders",
                        moved.Effected, moved.Ended, moved.Reminders);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Movements failed; will retry in {Interval}", interval);
            }

            try
            {
                // Phase 33 (docs/44): approved separations complete the day after the last working day.
                using var scope = scopes.CreateScope();
                var left = await scope.ServiceProvider.GetRequiredService<Application.Employees.SeparationService>().RunDailyAsync(today, stoppingToken);
                if (left.Completed > 0) logger.LogInformation("Separations: {Completed} employees left GREL", left.Completed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Separations failed; will retry in {Interval}", interval);
            }

            try
            {
                // Phase 30 (docs/45): leave starting tomorrow; approvers chased after 3 days.
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<Application.Leave.LeaveService>().RunDailyAsync(today, stoppingToken, remind: morning);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Leave reminders failed; will retry in {Interval}", interval);
            }

            try
            {
                // 1 Dec 2026 (Modules in use → "Move stages on automatically", off by default): stages whose requirements are all met move
                // on (shortlisting agreed by the HOD, interview scores all in, inductions finished on or after the start date).
                using var scope = scopes.CreateScope();
                var sp = scope.ServiceProvider;
                var shortlisted = await sp.GetRequiredService<Application.Shortlisting.ShortlistingService>().RunAutoShortlistAsync(stoppingToken);
                var validated = await sp.GetRequiredService<Application.Interviews.InterviewService>().RunAutoValidationAsync(stoppingToken);
                var inducted = await sp.GetRequiredService<Application.Onboarding.OnboardingService>().RunAutoCloseInductionsAsync(stoppingToken);
                if (shortlisted + validated + inducted > 0)
                    logger.LogInformation("Moved on automatically: {Shortlisted} shortlisted, {Validated} interview scores validated, {Inducted} inductions closed",
                        shortlisted, validated, inducted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Automatic stage moves failed; will retry in {Interval}", interval);
            }

            try
            {
                // 17 Nov 2026: the morning birthday and work-anniversary announcements (once a day, from HR's chosen hour).
                using var scope = scopes.CreateScope();
                var told = await scope.ServiceProvider.GetRequiredService<Application.Celebrations.CelebrationService>().RunMorningAsync(today, stoppingToken);
                if (told > 0) logger.LogInformation("Celebrations announced to {Count} members of staff", told);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Celebration announcements failed; will retry in {Interval}", interval);
            }

            // Phase 10: reminders and survey invitations, only from the morning (GMT) so nobody is messaged at night;
            // each one is sent once, whatever the interval. Read notifications older than 6 months are removed.
            if (morning)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var sp = scope.ServiceProvider;
                    var reminders = await sp.GetRequiredService<Application.Notifications.ReminderService>()
                        .RunAsync(DateTime.UtcNow, sp.GetRequiredService<Application.Settings.ISettingsStore>().GetInt(Domain.Settings.SettingCatalogue.ApprovalWaitingDays), stoppingToken); // Phase 16: System settings (falls back to Reminders:ApprovalWaitingDays)
                    var invited = await sp.GetRequiredService<Application.Surveys.SurveyService>().InviteDueAsync(DateTime.UtcNow, stoppingToken);
                    var purged = await sp.GetRequiredService<Application.Notifications.INotificationCenter>().PurgeAsync(DateTime.UtcNow.AddMonths(-6), stoppingToken);
                    // docs/34: contracts ending in 90 / 60 / 30 / 7 days.
                    var contracts = await sp.GetRequiredService<Application.Employees.ContractAlertService>().RunAsync(DateOnly.FromDateTime(DateTime.UtcNow), stoppingToken);
                    // Phase 27 stage C: onboarding document reminders, overdue notices and the RO's daily digest.
                    var documents = await sp.GetRequiredService<Application.Onboarding.DocumentDeadlineService>().RunAsync(DateOnly.FromDateTime(DateTime.UtcNow), stoppingToken);
                    // docs/36: prompts kept for troubleshooting are cleared after 30 days; expired AI cache entries removed.
                    await sp.GetRequiredService<Application.Ai.IAiLogStore>().PurgeAsync(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow, stoppingToken);
                    if (reminders + invited + purged + contracts + documents.Reminders + documents.Overdue + documents.Digests > 0)
                        logger.LogInformation("Reminders sent: {Reminders}; survey invitations: {Invited}; old notifications removed: {Purged}; contract alerts: {Contracts}; " +
                                              "document reminders: {DocReminders}, overdue: {DocOverdue}, digests: {DocDigests}",
                            reminders, invited, purged, contracts, documents.Reminders, documents.Overdue, documents.Digests);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Reminders / surveys failed; will retry in {Interval}", interval);
                }
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}
