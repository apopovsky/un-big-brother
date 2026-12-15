using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class HelpWorkflow : CommandWorkflow
{
    public override bool IsVerificationRequired => false;

    protected override bool DoesAccept(string input) =>
        MatchesCommand(input, "/help") || MatchesCommand(input, "/start");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        await Notifier.Instruction(subscriber);
        return WorkflowResult.Finished;
    }
}
