using System.Collections.Concurrent;
using Microsoft.VisualStudio.Services.Common;
using Microsoft.VisualStudio.Services.WebApi;

namespace UnTaskAlert;

public interface IAzureDevOpsConnectionProvider
{
    VssConnection GetConnection(string url, string token);
}

public sealed class AzureDevOpsConnectionProvider : IAzureDevOpsConnectionProvider, IDisposable
{
    private readonly ConcurrentDictionary<(string Url, string Token), VssConnection> _connections = new();

    public VssConnection GetConnection(string url, string token)
    {
        var key = (url ?? string.Empty, token ?? string.Empty);
        return _connections.GetOrAdd(key, static k =>
            new VssConnection(new Uri(k.Url), new VssBasicCredential(string.Empty, k.Token)));
    }

    public void Dispose()
    {
        foreach (var connection in _connections.Values)
        {
            connection.Dispose();
        }
        _connections.Clear();
    }
}
