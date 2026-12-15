using Microsoft.Azure.Functions.Worker;

namespace CyVault.Api.Assistant;

/// <summary>
/// The nightly feedback intake: yesterday's (UTC) shared dislikes, cleaned, to
/// eval-candidates/{yyyy-MM-dd}.json. The schedule is the FeedbackIntakeSchedule app setting
/// (NCRONTAB, UTC; Bicep sets 02:00 every day). Without FeedbackIntake:Salt it logs and does nothing.
/// Diagram: docs/azure/assistant-feedback-to-evals.svg.
/// </summary>
public sealed class FeedbackIntakeFunction(FeedbackIntake intake, TimeProvider clock)
{
    [Function("FeedbackIntake")]
    public Task Run([TimerTrigger("%FeedbackIntakeSchedule%")] TimerInfo timer, CancellationToken cancellationToken) =>
        intake.RunAsync(FeedbackIntake.DayBefore(clock.GetUtcNow()), cancellationToken);
}
