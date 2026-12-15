using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public interface ICosmosContainerProvider
{
    Task<Container> GetContainerAsync(CancellationToken cancellationToken = default);
}

public sealed class CosmosContainerProvider(CosmosClient cosmosClient, ILogger<CosmosContainerProvider> logger)
    : ICosmosContainerProvider, IDisposable
{
    private const string DatabaseId = "UnBigBrotherDatabase";
    private const string ContainerId = "UnBigBrotherContainer";

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private Container _container;

    public async Task<Container> GetContainerAsync(CancellationToken cancellationToken = default)
    {
        if (_container != null)
        {
            return _container;
        }

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_container != null)
            {
                return _container;
            }

            var databaseResponse = await cosmosClient.CreateDatabaseIfNotExistsAsync(DatabaseId, cancellationToken: cancellationToken);
            var containerResponse = await databaseResponse.Database.CreateContainerIfNotExistsAsync(ContainerId, "/TelegramId", cancellationToken: cancellationToken);
            _container = containerResponse.Container;
            return _container;
        }
        catch (CosmosException ex)
        {
            logger.LogError(ex, "Failed to initialize Cosmos DB database/container.");
            throw;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public void Dispose() => _initLock.Dispose();
}

public class DbAccessor(ICosmosContainerProvider containerProvider, ILogger<DbAccessor> logger) : IDbAccessor
{
    public async Task AddOrUpdateSubscriber(Subscriber subscriber, CancellationToken cancellationToken)
    {
        var container = await containerProvider.GetContainerAsync(cancellationToken);
        await container.UpsertItemAsync(subscriber, cancellationToken: cancellationToken);
    }

    public async Task<Subscriber> GetSubscriberById(string telegramId, ILogger log)
    {
        if (string.IsNullOrWhiteSpace(telegramId))
        {
            return null;
        }

        var container = await containerProvider.GetContainerAsync();

        var query = new QueryDefinition("SELECT * FROM c WHERE c.id = @id")
            .WithParameter("@id", telegramId);

        using var iterator = container.GetItemQueryIterator<Subscriber>(query, requestOptions: new QueryRequestOptions { MaxItemCount = 1 });
        while (iterator.HasMoreResults)
        {
            var response = await iterator.ReadNextAsync();
            var subscriber = response.FirstOrDefault();
            if (subscriber != null)
            {
                return subscriber;
            }
        }

        return null;
    }

    public async Task<List<Subscriber>> GetSubscribers()
    {
        var container = await containerProvider.GetContainerAsync();
        var results = new List<Subscriber>();

        using var iterator = container.GetItemQueryIterator<Subscriber>(new QueryDefinition("SELECT * FROM c"));
        while (iterator.HasMoreResults)
        {
            var response = await iterator.ReadNextAsync();
            results.AddRange(response);
        }

        return results;
    }

    public async Task DeleteIfExists(Subscriber subscriber)
    {
        if (subscriber == null || string.IsNullOrWhiteSpace(subscriber.TelegramId))
        {
            return;
        }

        var container = await containerProvider.GetContainerAsync();

        try
        {
            await container.DeleteItemAsync<Subscriber>(subscriber.TelegramId, new PartitionKey(subscriber.TelegramId));
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            try
            {
                await container.DeleteItemAsync<Subscriber>(subscriber.TelegramId, PartitionKey.None);
            }
            catch (CosmosException notFound) when (notFound.StatusCode == HttpStatusCode.NotFound)
            {
                logger.LogInformation("Subscriber {TelegramId} was already deleted.", subscriber.TelegramId);
            }
        }
    }
}
