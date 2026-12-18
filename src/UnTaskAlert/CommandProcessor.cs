using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using UnTaskAlert.Commands.Workflow;
using UnTaskAlert.Common;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public class CommandProcessor(
    INotifier notifier,
    IDbAccessor dbAccessor,
    IPinGenerator pinGenerator,
    IOptions<Config> options,
    IServiceProvider serviceProvider,
    IEnumerable<CommandWorkflow> registeredWorkflows)
    : ICommandProcessor
{
    private readonly INotifier _notifier = Arg.NotNull(notifier, nameof(notifier));
    private readonly Config _config = Arg.NotNull(options.Value, nameof(options));
    private readonly IDbAccessor _dbAccessor = Arg.NotNull(dbAccessor, nameof(dbAccessor));
    private readonly IPinGenerator _pinGenerator = Arg.NotNull(pinGenerator, nameof(pinGenerator));
    private readonly IServiceProvider _serviceProvider = Arg.NotNull(serviceProvider, nameof(serviceProvider));
    private readonly IReadOnlyList<CommandWorkflow> _workflows = Arg.NotNull(registeredWorkflows, nameof(registeredWorkflows)).ToList();

    private const int PauseBeforeAnswer = 1000;

    private static void ClearActiveWorkflow(Subscriber subscriber)
    {
        subscriber.ActiveWorkflow = null;
        subscriber.ActiveWorkflowName = null;
        subscriber.ActiveWorkflowStep = null;
        subscriber.ActiveWorkflowExpirationUtc = null;
        subscriber.ActiveWorkflowData = null;
    }

    private static void PersistActiveWorkflowState(Subscriber subscriber, CommandWorkflow workflow)
    {
        subscriber.ActiveWorkflow = workflow;
        subscriber.ActiveWorkflowName = workflow.GetType().FullName;
        subscriber.ActiveWorkflowStep = workflow.CurrentStep;
        subscriber.ActiveWorkflowExpirationUtc = workflow.Expiration;
        subscriber.ActiveWorkflowData = workflow.Data;
    }

    public async Task Process(Update update, ILogger log, CancellationToken cancellationToken)
    {
        if (update == null)
        {
            return;
        }

        long chatId;
        string input;
        var isCallback = false;
        int? incomingMessageId = null;

        if (update.Type == UpdateType.Message)
        {
            input = update.Message?.Text;
            if (string.IsNullOrWhiteSpace(input) || update.Message?.Chat == null)
            {
                return;
            }
            chatId = update.Message.Chat.Id;
            incomingMessageId = update.Message.MessageId;
        }
        else if (update.Type == UpdateType.CallbackQuery)
        {
            var callback = update.CallbackQuery;
            input = callback?.Data;
            if (callback == null || string.IsNullOrWhiteSpace(input) || callback.Message?.Chat == null)
            {
                return;
            }

            chatId = callback.Message.Chat.Id;
            isCallback = true;
            await _notifier.AnswerCallbackQuery(callback.Id, cancellationToken: cancellationToken);
        }
        else
        {
            return;
        }

        log.LogInformation("Processing {UpdateType}. chatId={ChatId}", update.Type, chatId);
        await _notifier.Typing(chatId, cancellationToken);

        var subscriber = await _dbAccessor.GetSubscriberById(chatId.ToString(), log);
        var isNewUser = subscriber == null;

        if (isNewUser)
        {
            subscriber = await NewUserFlow(chatId, log, cancellationToken);
        }

        subscriber.LastIncomingMessageId = incomingMessageId;

        if (!isCallback && !string.IsNullOrWhiteSpace(subscriber.ActiveWorkflowName) && subscriber.ActiveWorkflow == null)
        {
            var restored = TryRestoreWorkflow(subscriber.ActiveWorkflowName);
            if (restored != null)
            {
                restored.CurrentStep = subscriber.ActiveWorkflowStep ?? 0;
                restored.Data = subscriber.ActiveWorkflowData;
                if (subscriber.ActiveWorkflowExpirationUtc.HasValue)
                {
                    restored.Expiration = subscriber.ActiveWorkflowExpirationUtc.Value;
                }

                if (restored.IsExpired)
                {
                    ClearActiveWorkflow(subscriber);
                }
                else
                {
                    restored.Inject(_serviceProvider, _config, log);
                    subscriber.ActiveWorkflow = restored;
                }
            }
            else
            {
                ClearActiveWorkflow(subscriber);
            }
        }

        log.LogInformation(
            "Subscriber state: TelegramId={TelegramId}, IsVerified={IsVerified}, VerificationAttempts={VerificationAttempts}, Email={Email}",
            subscriber.TelegramId,
            subscriber.IsVerified,
            subscriber.VerificationAttempts,
            subscriber.Email.MaskEmail());

        if (input.StartsWith("/abort", StringComparison.OrdinalIgnoreCase))
        {
            if (subscriber.ActiveWorkflow != null)
            {
                ClearActiveWorkflow(subscriber);
                await _dbAccessor.AddOrUpdateSubscriber(subscriber, cancellationToken);
                await _notifier.Respond(chatId, "Command aborted.");
            }
            else
            {
                await _notifier.Respond(chatId, "No active command.");
            }

            return;
        }

        // Inline button callbacks always execute their target command cleanly, bypassing stale multi-step workflows
        if (!isCallback && subscriber.ActiveWorkflow is { IsExpired: false })
        {
            var activeWorkflow = subscriber.ActiveWorkflow;
            var result = await activeWorkflow.Step(input, subscriber, chatId, cancellationToken);
            if (subscriber.IsDeleted)
            {
                return;
            }

            if (result == WorkflowResult.Finished)
            {
                ClearActiveWorkflow(subscriber);
            }
            else
            {
                PersistActiveWorkflowState(subscriber, activeWorkflow);
            }
            await _dbAccessor.AddOrUpdateSubscriber(subscriber, cancellationToken);
            return;
        }

        var commandWorkflow = ProcessInput(input, log);
        if (commandWorkflow == null)
        {
            log.LogInformation("Unrecognized command from chatId={ChatId}.", chatId);
            await _notifier.Respond(chatId, "I didn't recognize that command. Use /help to see the available commands.");
            return;
        }

        var workflowResult = await commandWorkflow.Step(input, subscriber, chatId, cancellationToken);

        if (subscriber.IsDeleted)
        {
            return;
        }

        if (workflowResult == WorkflowResult.Finished)
        {
            ClearActiveWorkflow(subscriber);
        }
        else
        {
            PersistActiveWorkflowState(subscriber, commandWorkflow);
        }
        await _dbAccessor.AddOrUpdateSubscriber(subscriber, cancellationToken);
    }

    private CommandWorkflow TryRestoreWorkflow(string workflowName)
    {
        if (string.IsNullOrWhiteSpace(workflowName))
        {
            return null;
        }

        return _workflows.FirstOrDefault(w => string.Equals(w.GetType().FullName, workflowName, StringComparison.Ordinal));
    }

    private async Task<Subscriber> NewUserFlow(long chatId, ILogger log, CancellationToken cancellationToken)
    {
        log.LogInformation("NewUserFlow() is executed for chatId '{ChatId}'", chatId);
        await Task.Delay(PauseBeforeAnswer, cancellationToken);
        var workflow = _workflows.OfType<AccountWorkflow>().FirstOrDefault() ?? new AccountWorkflow();
        workflow.Inject(_serviceProvider, _config, log);

        var subscriber = new Subscriber
        {
            Email = string.Empty,
            TelegramId = chatId.ToString(),
            StartWorkingHoursUtc = TimeSpan.Zero,
            EndWorkingHoursUtc = TimeSpan.Zero,
            HoursPerDay = ReportingService.HoursPerDay,
            IsVerified = false,
            Pin = _pinGenerator.GetRandomPin(),
            VerificationAttempts = 0,
            ActiveWorkflow = workflow,
        };

        PersistActiveWorkflowState(subscriber, workflow);

        await _dbAccessor.AddOrUpdateSubscriber(subscriber, cancellationToken);

        return subscriber;
    }

    private CommandWorkflow ProcessInput(string input, ILogger log)
    {
        foreach (var commandWorkflow in _workflows)
        {
            if (!commandWorkflow.Accepts(input)) continue;

            commandWorkflow.CurrentStep = 0;
            commandWorkflow.Data = null;
            commandWorkflow.Inject(_serviceProvider, _config, log);
            return commandWorkflow;
        }

        return null;
    }
}
