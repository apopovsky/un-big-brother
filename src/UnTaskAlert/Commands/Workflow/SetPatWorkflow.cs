using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UnTaskAlert.Common;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public class SetPatWorkflow : CommandWorkflow
{
    private IPatProtector _patProtector;
    private IWorkItemActionService _workItemActionService;
    private IAzureDevOpsConnectionProvider _connectionProvider;

    protected override void InjectDependencies(IServiceProvider serviceProvider)
    {
        _patProtector = serviceProvider.GetRequiredService<IPatProtector>();
        _workItemActionService = serviceProvider.GetRequiredService<IWorkItemActionService>();
        _connectionProvider = serviceProvider.GetRequiredService<IAzureDevOpsConnectionProvider>();
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, "/setpat");

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (CurrentStep == 0 && parts.Length >= 2 && parts[1].Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            subscriber.EncryptedPersonalAccessToken = null;
            await Notifier.Respond(chatId, "🗑️ Personal PAT removed. The bot will use the shared PAT (if configured).");
            return WorkflowResult.Finished;
        }

        if (!_patProtector.IsConfigured)
        {
            await Notifier.Respond(
                chatId,
                "⚠️ Personal PAT storage requires 'PatEncryptionKey' to be configured in the bot's environment settings. Until then, the shared AzureDevOpsAccessToken is used.");
            return WorkflowResult.Finished;
        }

        if (CurrentStep == 0)
        {
            CurrentStep = 1;
            await Notifier.SendHtmlMessage(
                chatId,
                "🔐 <b>Configure Personal Azure DevOps PAT</b>\n\n" +
                "Please paste your PAT in your next message (recommended scopes: <code>Work Items (Read &amp; Write)</code> + <code>Code (Read)</code>).\n" +
                "<i>Your message will be deleted immediately after saving and the token will be stored encrypted. Send /cancel to abort or <code>/setpat clear</code> to remove it.</i>");
            return WorkflowResult.Continue;
        }

        // Delete the incoming message containing the PAT immediately so it doesn't stay in chat history
        if (subscriber.LastIncomingMessageId.HasValue)
        {
            await Notifier.DeleteMessageSafe(chatId, subscriber.LastIncomingMessageId.Value);
        }

        var candidatePat = input.Trim();
        if (candidatePat.Length < 10)
        {
            await Notifier.Respond(chatId, "❌ That does not look like a valid PAT. Please try again or send /cancel.");
            return WorkflowResult.Continue;
        }

        var testConnection = _connectionProvider.GetConnection(Config.AzureDevOpsAddress, candidatePat);
        var isValid = await _workItemActionService.ValidateConnectionAsync(testConnection);
        if (!isValid)
        {
            Logger.LogWarning("Personal PAT validation failed for subscriber {TelegramId} ({Email}).", subscriber.TelegramId, subscriber.Email.MaskEmail());
            await Notifier.Respond(chatId, "❌ Could not authenticate with Azure DevOps using that PAT. Please verify the token and try again, or send /cancel.");
            return WorkflowResult.Continue;
        }

        subscriber.EncryptedPersonalAccessToken = _patProtector.Protect(candidatePat);
        Logger.LogInformation("Personal PAT updated for subscriber {TelegramId} ({Email}).", subscriber.TelegramId, subscriber.Email.MaskEmail());
        await Notifier.Respond(chatId, "✅ Personal PAT validated and saved securely (encrypted). All work item actions will now run under your identity.");
        return WorkflowResult.Finished;
    }
}
