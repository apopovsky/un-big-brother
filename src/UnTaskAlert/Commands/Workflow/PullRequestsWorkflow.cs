using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UnTaskAlert.Common;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class PullRequestsWorkflow : CommandWorkflow
{
    private IWorkItemActionService _workItemActionService;
    private IAzureDevOpsConnectionProvider _connectionProvider;
    private ISubscriberTokenResolver _tokenResolver;

    protected override void InjectDependencies(IServiceProvider serviceProvider)
    {
        _workItemActionService = serviceProvider.GetRequiredService<IWorkItemActionService>();
        _connectionProvider = serviceProvider.GetRequiredService<IAzureDevOpsConnectionProvider>();
        _tokenResolver = serviceProvider.GetRequiredService<ISubscriberTokenResolver>();
    }

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        if (subscriber.AzureDevOpsProjects == null || subscriber.AzureDevOpsProjects.Count == 0)
        {
            await Notifier.Respond(chatId,
                "Please set your Azure DevOps project(s) first. Use /setsettings and set Projects=MeetingChannel (or Projects=ProjA,ProjB).\n" +
                "Example: Projects=MeetingChannel");
            return WorkflowResult.Finished;
        }

        try
        {
            var token = _tokenResolver.ResolveToken(subscriber);
            var connection = _connectionProvider.GetConnection(Config.AzureDevOpsAddress, token);
            var detailedPrs = await _workItemActionService.GetDetailedPullRequestsAsync(
                connection,
                Config.AzureDevOpsAddress,
                subscriber.Email,
                subscriber.AzureDevOpsProjects,
                includeReviewing: false,
                Logger);

            await Notifier.DetailedPullRequests(subscriber, detailedPrs);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to query detailed pull requests for {Email}", subscriber.Email.MaskEmail());
            await Notifier.Respond(chatId, "Could not retrieve pull requests. Ensure your PAT has 'Code (Read)' scope.");
        }

        return WorkflowResult.Finished;
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/pr");
}
