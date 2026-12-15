using Microsoft.Extensions.Logging;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public interface IMonitoringService
{
    Task PerformMonitoring(Subscriber subscriber, string url, string token, ILogger log, CancellationToken cancellationToken);
    Task PerformMonitoringForAll(IReadOnlyList<Subscriber> subscribers, string url, string token, ILogger log, CancellationToken cancellationToken);
}
