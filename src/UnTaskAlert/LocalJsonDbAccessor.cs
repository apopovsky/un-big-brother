using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using UnTaskAlert.Models;

namespace UnTaskAlert;

/// <summary>
/// Lightweight file-backed <see cref="IDbAccessor"/> for local development without Cosmos DB Emulator.
/// Activated via Config.UseLocalJsonDb = true.
/// </summary>
public sealed class LocalJsonDbAccessor : IDbAccessor
{
    private static readonly SemaphoreSlim FileLock = new(1, 1);
    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.Indented,
    };

    private readonly string _filePath;
    private readonly ILogger<LocalJsonDbAccessor> _logger;

    public LocalJsonDbAccessor(IOptions<Config> options, ILogger<LocalJsonDbAccessor> logger)
    {
        _logger = logger;
        var configuredPath = options?.Value?.LocalJsonDbPath;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            _filePath = Path.Combine(ResolveProjectOrBaseDir(), ".local-db", "subscribers.json");
        }
        else if (Path.IsPathRooted(configuredPath))
        {
            _filePath = configuredPath;
        }
        else
        {
            _filePath = Path.GetFullPath(Path.Combine(ResolveProjectOrBaseDir(), configuredPath));
        }
    }

    private static string ResolveProjectOrBaseDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "UnTaskAlert.csproj")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    public LocalJsonDbAccessor(string filePath, ILogger<LocalJsonDbAccessor> logger)
    {
        _filePath = Path.GetFullPath(filePath);
        _logger = logger;
    }

    public async Task AddOrUpdateSubscriber(Subscriber subscriber, CancellationToken cancellationToken)
    {
        if (subscriber == null || string.IsNullOrWhiteSpace(subscriber.TelegramId))
        {
            return;
        }

        await FileLock.WaitAsync(cancellationToken);
        try
        {
            var items = await ReadAllUnsafeAsync(cancellationToken);
            var existingIdx = items.FindIndex(s => string.Equals(s.TelegramId, subscriber.TelegramId, StringComparison.Ordinal));
            if (existingIdx >= 0)
            {
                items[existingIdx] = subscriber;
            }
            else
            {
                items.Add(subscriber);
            }

            await WriteAllUnsafeAsync(items, cancellationToken);
            _logger.LogInformation("Saved subscriber {TelegramId} to local JSON DB.", subscriber.TelegramId);
        }
        finally
        {
            FileLock.Release();
        }
    }

    public async Task<Subscriber> GetSubscriberById(string telegramId, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(telegramId))
        {
            return null;
        }

        await FileLock.WaitAsync();
        try
        {
            var items = await ReadAllUnsafeAsync(CancellationToken.None);
            return items.FirstOrDefault(s => string.Equals(s.TelegramId, telegramId, StringComparison.Ordinal));
        }
        finally
        {
            FileLock.Release();
        }
    }

    public async Task<List<Subscriber>> GetSubscribers()
    {
        await FileLock.WaitAsync();
        try
        {
            return await ReadAllUnsafeAsync(CancellationToken.None);
        }
        finally
        {
            FileLock.Release();
        }
    }

    public async Task DeleteIfExists(Subscriber subscriber)
    {
        if (subscriber == null || string.IsNullOrWhiteSpace(subscriber.TelegramId))
        {
            return;
        }

        await FileLock.WaitAsync();
        try
        {
            var items = await ReadAllUnsafeAsync(CancellationToken.None);
            var removed = items.RemoveAll(s => string.Equals(s.TelegramId, subscriber.TelegramId, StringComparison.Ordinal));
            if (removed > 0)
            {
                await WriteAllUnsafeAsync(items, CancellationToken.None);
                _logger.LogInformation("Deleted subscriber {TelegramId} from local JSON DB.", subscriber.TelegramId);
            }
        }
        finally
        {
            FileLock.Release();
        }
    }

    private async Task<List<Subscriber>> ReadAllUnsafeAsync(CancellationToken ct)
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        var json = await File.ReadAllTextAsync(_filePath, Encoding.UTF8, ct);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        return JsonConvert.DeserializeObject<List<Subscriber>>(json, SerializerSettings) ?? [];
    }

    private async Task WriteAllUnsafeAsync(List<Subscriber> items, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonConvert.SerializeObject(items, SerializerSettings);
        await File.WriteAllTextAsync(_filePath, json, Encoding.UTF8, ct);
    }
}
