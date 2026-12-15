using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using UnTaskAlert.Common;

namespace UnTaskAlert.Functions;

public class TelegramBotBackgroundService : BackgroundService
{
    private readonly ITelegramBotClient _botClient;
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly ILogger<TelegramBotBackgroundService> _logger;
    private readonly IUpdateHandler _handler;

    public TelegramBotBackgroundService(ITelegramBotClient botClient, IServiceScopeFactory serviceScopeFactory, ILogger<TelegramBotBackgroundService> logger)
    {
        _botClient = botClient;
        _serviceScopeFactory = Arg.NotNull(serviceScopeFactory, nameof(serviceScopeFactory));
        _logger = logger;
        _handler = new DefaultUpdateHandler(HandleUpdateAsync, HandleErrorAsync);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var webhookInfo = await _botClient.GetWebhookInfo(cancellationToken: stoppingToken);
                if (!string.IsNullOrWhiteSpace(webhookInfo.Url))
                {
                    var webhookHost = Uri.TryCreate(webhookInfo.Url, UriKind.Absolute, out var webhookUri)
                        ? webhookUri.Host
                        : "invalid-url";

                    _logger.LogWarning("Telegram webhook is active on host {WebhookHost}. Deleting webhook and switching to polling.", webhookHost);
                    await _botClient.DeleteWebhook(dropPendingUpdates: false, cancellationToken: stoppingToken);
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }

                _logger.LogInformation("Starting Telegram bot receiving loop.");
                _botClient.StartReceiving(_handler, cancellationToken: stoppingToken);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Telegram bot listener crashed. Restarting in 5 seconds...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
    {
        _logger.LogTrace("Handling update: {UpdateType}", update.Type);
        if (update.Type is not (UpdateType.Message or UpdateType.CallbackQuery))
        {
            return;
        }

        var chatId = update.Type == UpdateType.Message
            ? update.Message?.Chat?.Id
            : update.CallbackQuery?.Message?.Chat?.Id;

        try
        {
            _logger.LogInformation("Update received. Type={UpdateType}, ChatId={ChatId}", update.Type, chatId);

            // Crear un scope para resolver dependencias scoped
            using var scope = _serviceScopeFactory.CreateScope();
            var commandProcessor = scope.ServiceProvider.GetRequiredService<ICommandProcessor>();

            await commandProcessor.Process(update, _logger, cancellationToken);
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception.ToString());
            _logger.LogError(exception, "Error processing the update.");
            if (chatId.HasValue)
            {
                try
                {
                    await _botClient.SendMessage(chatId.Value, "Could not process your request.", cancellationToken: cancellationToken);
                }
                catch (Exception e)
                {
                    Debug.WriteLine(e.ToString());
                    _logger.LogError(e, "Error sending error response.");
                }
            }
        }
    }

    private Task HandleErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken cancellationToken)
    {
        _logger.LogError(exception, "Error processing");
        return Task.CompletedTask;
    }
}
