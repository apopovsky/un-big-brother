using Microsoft.Extensions.Logging;
using Microsoft.TeamFoundation.WorkItemTracking.WebApi;
using Microsoft.TeamFoundation.WorkItemTracking.WebApi.Models;
using Microsoft.VisualStudio.Services.WebApi;
using UnTaskAlert.Common;
using UnTaskAlert.Models;

namespace UnTaskAlert;

public class BacklogAccessor(IQueryBuilder queryBuilder) : IBacklogAccessor
{
    public async Task<ActiveTasksInfo> GetActiveWorkItems(VssConnection connection, string name, ILogger log)
    {
        var query = queryBuilder.GetActiveWorkItemsQuery(name);

        var wiql = new Wiql { Query = query };

        var client = await connection.GetClientAsync<WorkItemTrackingHttpClient>();
        try
        {
            log.LogInformation("Executing active work items query for user {User}", name.MaskEmail());
            var queryResult = await client.QueryByWiqlAsync(wiql);
            IList<WorkItem> tasks = new List<WorkItem>();
            if (queryResult.WorkItems.Any())
            {
                tasks = await GetWorkItemsById(connection, queryResult.WorkItems.Select(x => x.Id).ToList());
            }

            var result = new ActiveTasksInfo
            {
                ActiveTaskCount = queryResult.WorkItems.Count(),
                User = name,
                TasksInfo = queryResult.WorkItems.Select(i => new TaskInfo
                { Id = i.Id, Title = tasks.First(x => x.Id == i.Id).Fields["System.Title"].ToString() }).ToList(),
            };
            log.LogInformation("Query Result: HasActiveTask is '{HasActiveTasks}', ActiveTaskCount is '{ActiveTaskCount}'", result.HasActiveTasks, result.ActiveTaskCount);

            return result;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Exception occurred while executing active work items query for user {User}", name.MaskEmail());
            throw new InvalidOperationException($"Error executing active work items query for user {name.MaskEmail()}", ex);
        }
    }

    public async Task<Dictionary<string, ActiveTasksInfo>> GetAllActiveWorkItems(VssConnection connection, ILogger log)
    {
        var query = queryBuilder.GetAllActiveWorkItemsQuery();
        var wiql = new Wiql { Query = query };
        var client = await connection.GetClientAsync<WorkItemTrackingHttpClient>();

        try
        {
            log.LogInformation("Executing global active work items query");
            var queryResult = await client.QueryByWiqlAsync(wiql);
            var ids = queryResult.WorkItems.Select(w => w.Id).ToList();
            if (ids.Count == 0)
            {
                return new Dictionary<string, ActiveTasksInfo>(StringComparer.OrdinalIgnoreCase);
            }

            var workItems = await GetWorkItemsById(connection, ids, WorkItemExpand.Fields);
            var grouped = new Dictionary<string, ActiveTasksInfo>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in workItems)
            {
                if (item.Id == null || !item.Fields.TryGetValue("System.AssignedTo", out var assignedObj) || assignedObj == null)
                {
                    continue;
                }

                var uniqueName = assignedObj is IdentityRef identity
                    ? identity.UniqueName
                    : assignedObj.ToString();

                if (string.IsNullOrWhiteSpace(uniqueName))
                {
                    continue;
                }

                uniqueName = uniqueName.Trim();

                if (!grouped.TryGetValue(uniqueName, out var info))
                {
                    info = new ActiveTasksInfo
                    {
                        User = uniqueName,
                        TasksInfo = new List<TaskInfo>(),
                    };
                    grouped[uniqueName] = info;
                }

                var title = item.Fields.TryGetValue("System.Title", out var titleObj) ? titleObj?.ToString() : string.Empty;
                info.TasksInfo.Add(new TaskInfo { Id = item.Id.Value, Title = title });
                info.ActiveTaskCount = info.TasksInfo.Count;
            }

            log.LogInformation("Global active query found {TaskCount} active tasks across {UserCount} users.", workItems.Count, grouped.Count);
            return grouped;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Exception occurred while executing global active work items query");
            throw new InvalidOperationException("Error executing global active work items query", ex);
        }
    }

    public async Task<List<int>> GetWorkItemsForPeriod(VssConnection connection, string username, DateTime dateTime,
        DateTime? dateTo, ILogger log)
    {
        var query = queryBuilder.GetWorkItemsByDate(username, dateTime, dateTo);

        var wiql = new Wiql { Query = query };

        var client = await connection.GetClientAsync<WorkItemTrackingHttpClient>();
        try
        {
            log.LogInformation("Executing period work items query for user {UserName} ({From:yyyy-MM-dd}..{To:yyyy-MM-dd})", username.MaskEmail(), dateTime, dateTo ?? DateTime.UtcNow);
            var result = await client.QueryByWiqlAsync(wiql, timePrecision: true);
            return result.WorkItems.Select(w => w.Id).ToList();
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Exception occurred while executing period work items query for user {UserName}", username.MaskEmail());
            throw new InvalidOperationException($"Error executing period work items query for user {username.MaskEmail()}", ex);
        }
    }

    public async Task<IList<WorkItem>> GetWorkItemsById(VssConnection connection, List<int> workItemsIds)
    {
        return await GetWorkItemsById(connection, workItemsIds, WorkItemExpand.Fields);
    }

    public async Task<IList<WorkItem>> GetWorkItemsById(VssConnection connection, List<int> workItemsIds, WorkItemExpand expand = WorkItemExpand.Fields)
    {
        if (workItemsIds == null || workItemsIds.Count == 0)
        {
            return Array.Empty<WorkItem>();
        }

        const int batchSize = 200;
        var client = await connection.GetClientAsync<WorkItemTrackingHttpClient>();
        if (workItemsIds.Count <= batchSize)
        {
            return await client.GetWorkItemsAsync(workItemsIds, expand: expand);
        }

        var chunks = workItemsIds.Chunk(batchSize).ToList();
        var batchTasks = chunks.Select(chunk => client.GetWorkItemsAsync(chunk, expand: expand));
        var results = await Task.WhenAll(batchTasks);
        return results.SelectMany(r => r).ToList();
    }

    public async Task<IList<WorkItemUpdate>> GetWorkItemUpdates(VssConnection connection, int workItemId)
    {
        var client = await connection.GetClientAsync<WorkItemTrackingHttpClient>();
        return await client.GetUpdatesAsync(workItemId);
    }

    public async Task<TimeSpan> GetWorkItemActiveTime(VssConnection connection, int workItemId)
    {
        var updates = await GetWorkItemUpdates(connection, workItemId);
        DateTime? activeStart = null;
        var activeTime = TimeSpan.Zero;
        foreach (var itemUpdate in updates)
        {
            if (itemUpdate.Fields == null || !itemUpdate.Fields.TryGetValue("System.State", out var updateField)) continue;
            if (updateField.NewValue.ToString() == "Active")
            {
                activeStart = (DateTime)itemUpdate.Fields["System.ChangedDate"].NewValue;
            }

            if (activeStart.HasValue && itemUpdate.Fields["System.State"].NewValue.ToString() != "Active")
            {
                var activeEnd = (DateTime)itemUpdate.Fields["System.ChangedDate"].NewValue;
                var span = activeEnd - activeStart;
                activeTime = activeTime.Add(span.GetValueOrDefault());
                activeStart = null;
            }
        }

        //Add running active time to current active task
        if (activeStart.HasValue)
        {
            var span = DateTime.UtcNow - activeStart;
            activeTime = activeTime.Add(span.GetValueOrDefault());
        }

        return activeTime;
    }

    public async Task<WorkItem> GetParentUserStory(VssConnection connection, int workItemId)
    {
        var client = await connection.GetClientAsync<WorkItemTrackingHttpClient>();
        WorkItem workItem;
        try
        {
            workItem = await client.GetWorkItemAsync(workItemId, expand: WorkItemExpand.Relations);
        }
        catch
        {
            // If the work item does not exist or cannot be retrieved, return null
            return null;
        }

        var parentRelation = workItem.Relations?.FirstOrDefault(r => r.Rel == "System.LinkTypes.Hierarchy-Reverse");
        if (parentRelation == null)
        {
            return null;
        }

        int parentId;
        if (!int.TryParse(parentRelation.Url.Split('/').Last(), out parentId))
        {
            // If the parentId cannot be parsed, return null
            return null;
        }

        try
        {
            return await client.GetWorkItemAsync(parentId);
        }
        catch
        {
            // If the parent work item does not exist or cannot be retrieved, return null
            return null;
        }
    }

    public List<int> GetChildTaskIds(VssConnection connection, WorkItem userStory)
    {
        var childLinks = userStory.Relations?.Where(r => r.Rel == "System.LinkTypes.Hierarchy-Forward").ToList();
        if (childLinks == null || childLinks.Count == 0)
            return new List<int>();
        return childLinks.Select(l => int.Parse(l.Url.Split('/').Last())).ToList();
    }
}
