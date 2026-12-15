using System.Globalization;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class HealthcheckWorkflow : CommandWorkflow
{
    private const string HealthcheckCommand = "/healthcheck";

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        double threshold = 0;
        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1)
        {
            var raw = parts[1].Trim().TrimEnd('%').Replace(',', '.');
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
            {
                threshold = parsed > 1 ? parsed / 100.0 : parsed;
            }
        }

        await ReportingService.CreateHealthCheckReport(subscriber,
            Config.AzureDevOpsAddress,
            Config.AzureDevOpsAccessToken,
            DateUtils.StartOfMonth(),
            threshold,
            Logger);

        return WorkflowResult.Finished;
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, HealthcheckCommand);
}
