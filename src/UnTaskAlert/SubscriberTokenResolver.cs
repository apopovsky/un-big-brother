using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public interface ISubscriberTokenResolver
{
    string ResolveToken(Subscriber subscriber);
    bool HasPersonalPat(Subscriber subscriber);
}

public class SubscriberTokenResolver(
    IPatProtector patProtector,
    IOptions<Config> options,
    ILogger<SubscriberTokenResolver> logger) : ISubscriberTokenResolver
{
    private readonly Config _config = options.Value;

    public string ResolveToken(Subscriber subscriber)
    {
        if (subscriber != null && !string.IsNullOrWhiteSpace(subscriber.EncryptedPersonalAccessToken))
        {
            if (patProtector.IsConfigured)
            {
                try
                {
                    return patProtector.Unprotect(subscriber.EncryptedPersonalAccessToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to decrypt personal PAT for subscriber {TelegramId}; falling back to shared PAT.", subscriber.TelegramId);
                }
            }
            else
            {
                logger.LogWarning("Subscriber {TelegramId} has an encrypted PAT stored, but PatEncryptionKey is not configured.", subscriber.TelegramId);
            }
        }

        return _config.AzureDevOpsAccessToken;
    }

    public bool HasPersonalPat(Subscriber subscriber) =>
        subscriber != null && !string.IsNullOrWhiteSpace(subscriber.EncryptedPersonalAccessToken);
}
