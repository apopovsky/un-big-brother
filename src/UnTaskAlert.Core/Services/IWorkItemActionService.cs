using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.Services.WebApi;
using UnTaskAlert.Core.Models;

namespace UnTaskAlert.Core.Services;

public interface IWorkItemActionService
{
    Task<WorkItemSummary?> GetWorkItemSummaryAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, CancellationToken ct = default);
    Task<WorkItemSummary> AssignWorkItemAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, string userEmail, CancellationToken ct = default);
    Task<WorkItemSummary> CreateChildTaskAsync(VssConnection connection, string azureDevOpsAddress, CreateChildTaskRequest request, CancellationToken ct = default);
    Task<WorkItemSummary> ActivateWorkItemAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, bool alsoActivateParent = true, CancellationToken ct = default);
    Task<WorkItemSummary> CloseTaskAsync(VssConnection connection, string azureDevOpsAddress, int workItemId, double completedWorkHours, CancellationToken ct = default);
    Task<List<WorkItemSummary>> GetActiveTasksOrderedByOldestAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, ILogger log, CancellationToken ct = default);
    Task<List<WorkItemSummary>> GetNewTasksForUserAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, ILogger log, CancellationToken ct = default);
    Task<List<WorkItemSummary>> GetUserBoardItemsAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, IEnumerable<string>? projects, ILogger log, CancellationToken ct = default);
    Task<List<WorkItemSummary>> GetSharedQueryItemsAsync(VssConnection connection, string azureDevOpsAddress, string project, string queryPath, ILogger log, CancellationToken ct = default);
    Task<BoardColumnMoveResult> MoveToBoardColumnAsync(VssConnection connection, string project, string team, int workItemId, string targetColumn, ILogger log, CancellationToken ct = default);
    Task<double> GetTodayCompletedHoursAsync(VssConnection connection, string userEmail, DateTime localDate, ILogger log, CancellationToken ct = default);
    Task<List<PrDetailedInfo>> GetDetailedPullRequestsAsync(VssConnection connection, string azureDevOpsAddress, string userEmail, IEnumerable<string> projectNames, bool includeReviewing, ILogger log, CancellationToken ct = default);
    Task<bool> ValidateConnectionAsync(VssConnection connection, CancellationToken ct = default);
}
