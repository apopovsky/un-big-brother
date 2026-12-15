using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using UnTaskAlert.Common;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public abstract class CommandWorkflow
{
    private bool _isInitialized;

    private const int PauseBeforeAnswer = 2000;

    protected ILogger Logger { get; set; }
    protected INotifier Notifier { get; set; }
    protected IReportingService ReportingService { get; set; }
    protected Config Config { get; set; }

    [JsonIgnore]
    public virtual bool IsVerificationRequired => true;
    [JsonIgnore]
    public bool IsExpired => DateTime.UtcNow > Expiration;
    public DateTime Expiration { get; set; } = DateTime.UtcNow.AddMinutes(5);
    public int CurrentStep { get; set; }

    public void Inject(IServiceProvider serviceProvider, Config config, ILogger log)
    {
        Logger = log;
        Config = Arg.NotNull(config, nameof(config));
        Arg.NotNull(serviceProvider, nameof(serviceProvider));
        Notifier = Arg.NotNull(serviceProvider.GetService<INotifier>(), $"Could not resolve '{nameof(INotifier)}'");
        ReportingService = Arg.NotNull(serviceProvider.GetService<IReportingService>(), $"Could not resolve '{nameof(IReportingService)}'");

        InjectDependencies(serviceProvider);

        _isInitialized = true;
    }

    protected virtual void InjectDependencies(IServiceProvider serviceProvider)
    {
    }

    public async Task<WorkflowResult> Step(string input, Subscriber subscriber, long chatId, CancellationToken cancellationToken)
    {
        Logger.LogInformation("Executing workflow {WorkflowType} for subscriber '{TelegramId}'", GetType().Name, subscriber.TelegramId);

        if (!_isInitialized)
        {
            throw new InvalidOperationException("Workflow is not initialized. Call 'Inject' first.");
        }

        if (IsVerificationRequired && !subscriber.IsVerified)
        {
            Logger.LogInformation("Command is available only for verified users. TelegramId={TelegramId}", subscriber.TelegramId);
            await Notifier.Respond(chatId, "Verification is required. Use /email to verify your account.");
            return WorkflowResult.Finished;
        }

        if (!IsVerificationRequired && !subscriber.IsVerified)
        {
            // making a pause for security reasons
            Logger.LogInformation("Pause responding for {PauseDuration} ms", PauseBeforeAnswer);
            await Task.Delay(PauseBeforeAnswer, cancellationToken);
        }

        if (input.Equals("/cancel", StringComparison.OrdinalIgnoreCase))
        {
            await Notifier.Respond(chatId, "Command cancelled.");
            return WorkflowResult.Finished;
        }

        try
        {
            await Notifier.Typing(chatId, cancellationToken);
            return await PerformStep(input, subscriber, chatId);
        }
        catch (Exception e)
        {
            Logger.LogError(e, "Something bad happened to the bot :(");
            await Notifier.Respond(chatId, "Something bad happened to the bot :(");
            return WorkflowResult.Finished;
        }
    }

    public bool Accepts(string input)
    {
        if (input.Equals("/exit", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return DoesAccept(input);
    }

    protected static bool MatchesCommand(string input, string command)
    {
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        var trimmed = input.TrimStart();
        if (!trimmed.StartsWith(command, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (trimmed.Length == command.Length)
        {
            return true;
        }

        var next = trimmed[command.Length];
        return char.IsWhiteSpace(next) || next == '@';
    }

    public string Data { get; set; }

    protected abstract bool DoesAccept(string input);
    protected abstract Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId);
}

public enum WorkflowResult
{
    Continue,
    Finished,
}
