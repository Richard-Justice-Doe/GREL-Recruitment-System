using Grsms.Application.Ai;

namespace Grsms.Web.Workers;

/// <summary>
/// 2 Dec 2026 (AI in the ATS, AI-1 and AI-4): reads scanned CVs with AI ("Reading scanned CVs") and writes the AI CV match
/// summary of new applications in the background, every
/// "Ai:BackgroundIntervalSeconds" (default 120), so applying never waits for AI. It does nothing unless the Super Admin has
/// switched on both "CV match summaries" and "CV match summaries for every application" (AI settings). Advisory only: it never
/// changes a score or a status (user's decision). Switch the worker off with "Ai:Background" = false (the automated tests do).
/// </summary>
public class AiScreeningWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<AiScreeningWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Ai:Background", true)) return;
        var interval = TimeSpan.FromSeconds(Math.Max(30, config.GetValue("Ai:BackgroundIntervalSeconds", 120)));
        await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); // after start-up

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // AI-4 first: a scanned CV read now gets its summary in the same run.
                using (var scope = scopes.CreateScope())
                    await scope.ServiceProvider.GetRequiredService<Application.Applications.AtsService>().ReadScannedCvsAsync(stoppingToken);
                using (var scope = scopes.CreateScope())
                {
                    var made = await scope.ServiceProvider.GetRequiredService<AiSummaryService>().RunAutomaticCvSummariesAsync(stoppingToken);
                    if (made > 0) logger.LogInformation("AI: {Count} CV match summaries written", made);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "AI CV match summaries failed; will retry in {Interval}", interval);
            }
            await Task.Delay(interval, stoppingToken);
        }
    }
}
