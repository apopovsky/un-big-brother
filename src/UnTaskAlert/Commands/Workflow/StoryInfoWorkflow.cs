using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class StoryInfoWorkflow : CommandWorkflow
{
    protected override bool DoesAccept(string input) => MatchesCommand(input, "/storyinfo");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var storyId))
        {
            await Notifier.Respond(chatId, "Uso: /storyinfo [id de User Story]");
            return WorkflowResult.Finished;
        }
        await ReportingService.StoryInfoReport(subscriber, Config.AzureDevOpsAddress, Config.AzureDevOpsAccessToken, storyId, Logger);
        return WorkflowResult.Finished;
    }
}
