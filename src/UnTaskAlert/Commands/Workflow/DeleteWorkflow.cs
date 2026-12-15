using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UnTaskAlert.Common;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class DeleteWorkflow : CommandWorkflow
{
    private IDbAccessor _dbAccessor;

    private enum Steps
    {
        AskConfirmation = 0,
        Confirm = 1,
    }

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        if (CurrentStep == (int)Steps.AskConfirmation)
        {
            CurrentStep = (int)Steps.Confirm;
            await Notifier.Respond(chatId, "Are you sure you want to delete your account? Reply Y/N (or /cancel).");
            return WorkflowResult.Continue;
        }

        var answer = (input ?? string.Empty).Trim();
        if (!answer.Equals("y", StringComparison.OrdinalIgnoreCase) &&
            !answer.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            await Notifier.Respond(chatId, "Account deletion cancelled.");
            return WorkflowResult.Finished;
        }

        Logger.LogInformation("Deleting subscriber '{TelegramId}'", subscriber.TelegramId);
        await _dbAccessor.DeleteIfExists(subscriber);
        subscriber.IsDeleted = true;
        await Notifier.Respond(chatId, "Your account has been deleted.");

        return WorkflowResult.Finished;
    }

    protected override void InjectDependencies(IServiceProvider serviceProvider)
    {
        _dbAccessor = Arg.NotNull(serviceProvider.GetService<IDbAccessor>(), $"{nameof(IDbAccessor)} is not resolved");
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/delete");
}
