using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.TeamFoundation.Core.WebApi.Types;
using Microsoft.TeamFoundation.SourceControl.WebApi;
using Microsoft.TeamFoundation.Work.WebApi;
using Microsoft.TeamFoundation.WorkItemTracking.WebApi;
using Microsoft.TeamFoundation.WorkItemTracking.WebApi.Models;
using Microsoft.VisualStudio.Services.WebApi;
using Microsoft.VisualStudio.Services.WebApi.Patch;
using Microsoft.VisualStudio.Services.WebApi.Patch.Json;
using UnTaskAlert.Core.Models;

namespace UnTaskAlert.Core.Services;

public class WorkItemActionService : IWorkItemActionService
{
    private const int MaxConcurrency = 6;
    private const int BatchSize = 200;

    public async Task<bool> ValidateConnectionAsync(VssConnection connection, CancellationToken ct = default)
    {
        try
        {
            await connection.ConnectAsync(ct);
            return connection.HasAuthenticated;
        }
        catch
        {
            return false;
        }
    }

    public async Task<WorkItemSummary?> GetWorkItemSummaryAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        int workItemId,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        try
        {
            var item = await witClient.GetWorkItemAsync(workItemId, expand: WorkItemExpand.Relations, cancellationToken: ct);
            return MapWorkItem(item, azureDevOpsAddress);
        }
        catch
        {
            return null;
        }
    }

    public async Task<WorkItemSummary> AssignWorkItemAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        int workItemId,
        string userEmail,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var patch = new JsonPatchDocument
        {
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.AssignedTo",
                Value = userEmail
            }
        };

        var updated = await witClient.UpdateWorkItemAsync(patch, workItemId, expand: WorkItemExpand.Relations, cancellationToken: ct);
        return MapWorkItem(updated, azureDevOpsAddress);
    }

    public async Task<WorkItemSummary> CreateChildTaskAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        CreateChildTaskRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ParentId <= 0)
        {
            throw new ArgumentException("ParentId must be greater than zero.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Title is required.", nameof(request));
        }

        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var parent = await witClient.GetWorkItemAsync(request.ParentId, expand: WorkItemExpand.Fields, cancellationToken: ct);

        var project = GetFieldString(parent, "System.TeamProject");
        if (string.IsNullOrWhiteSpace(project))
        {
            throw new InvalidOperationException($"Could not determine team project from parent work item #{request.ParentId}.");
        }

        var areaPath = GetFieldString(parent, "System.AreaPath");
        var iterationPath = GetFieldString(parent, "System.IterationPath");

        var patch = new JsonPatchDocument
        {
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.Title",
                Value = request.Title.Trim()
            },
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/Microsoft.VSTS.Common.Activity",
                Value = string.IsNullOrWhiteSpace(request.Activity) ? "Development" : request.Activity.Trim()
            },
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/Microsoft.VSTS.Scheduling.OriginalEstimate",
                Value = request.OriginalEstimate > 0 ? request.OriginalEstimate : 2.0
            },
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/relations/-",
                Value = new
                {
                    rel = "System.LinkTypes.Hierarchy-Reverse",
                    url = parent.Url
                }
            }
        };

        if (!string.IsNullOrWhiteSpace(request.AssignedTo))
        {
            patch.Add(new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.AssignedTo",
                Value = request.AssignedTo.Trim()
            });
        }

        if (!string.IsNullOrWhiteSpace(areaPath))
        {
            patch.Add(new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.AreaPath",
                Value = areaPath
            });
        }

        if (!string.IsNullOrWhiteSpace(iterationPath))
        {
            patch.Add(new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.IterationPath",
                Value = iterationPath
            });
        }

        var created = await witClient.CreateWorkItemAsync(patch, project, "Task", cancellationToken: ct);
        var createdId = created.Id ?? throw new InvalidOperationException("Azure DevOps did not return an ID for the created task.");

        if (request.ActivateTask)
        {
            created = await SetWorkItemStateAsync(witClient, createdId, "Active", ct);
        }

        if (request.ActivateParent)
        {
            var parentState = GetFieldString(parent, "System.State");
            if (string.Equals(parentState, "New", StringComparison.OrdinalIgnoreCase))
            {
                await SetWorkItemStateAsync(witClient, request.ParentId, "Active", ct);
            }
        }

        var summary = MapWorkItem(created, azureDevOpsAddress);
        summary.ParentId = request.ParentId;
        summary.ParentTitle = GetFieldString(parent, "System.Title");
        return summary;
    }

    public async Task<WorkItemSummary> ActivateWorkItemAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        int workItemId,
        bool alsoActivateParent = true,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var updated = await SetWorkItemStateAsync(witClient, workItemId, "Active", ct);
        var summary = MapWorkItem(updated, azureDevOpsAddress);

        if (alsoActivateParent && summary.ParentId.HasValue)
        {
            try
            {
                var parent = await witClient.GetWorkItemAsync(summary.ParentId.Value, expand: WorkItemExpand.Fields, cancellationToken: ct);
                var parentState = GetFieldString(parent, "System.State");
                if (string.Equals(parentState, "New", StringComparison.OrdinalIgnoreCase))
                {
                    await SetWorkItemStateAsync(witClient, summary.ParentId.Value, "Active", ct);
                }

                summary.ParentTitle = GetFieldString(parent, "System.Title");
            }
            catch
            {
                // Best effort parent activation
            }
        }

        return summary;
    }

    public async Task<WorkItemSummary> CloseTaskAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        int workItemId,
        double completedWorkHours,
        CancellationToken ct = default)
    {
        if (completedWorkHours <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(completedWorkHours), "Completed work hours must be positive.");
        }

        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var patch = new JsonPatchDocument
        {
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/Microsoft.VSTS.Scheduling.CompletedWork",
                Value = Math.Round(completedWorkHours, 2)
            },
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.State",
                Value = "Closed"
            }
        };

        var updated = await witClient.UpdateWorkItemAsync(patch, workItemId, expand: WorkItemExpand.Relations, cancellationToken: ct);
        return MapWorkItem(updated, azureDevOpsAddress);
    }

    public async Task<List<WorkItemSummary>> GetActiveTasksOrderedByOldestAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        string userEmail,
        ILogger log,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var escapedEmail = EscapeWiql(userEmail);
        var wiql = new Wiql
        {
            Query = $"SELECT [System.Id] FROM WorkItems WHERE [System.WorkItemType] = 'Task' AND [System.AssignedTo] = '{escapedEmail}' AND [System.State] = 'Active'"
        };

        var queryResult = await witClient.QueryByWiqlAsync(wiql, cancellationToken: ct);
        var ids = queryResult.WorkItems.Select(w => w.Id).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var workItems = await GetWorkItemsBatchedAsync(witClient, ids, WorkItemExpand.Relations, ct);
        var summaries = workItems.Select(w => MapWorkItem(w, azureDevOpsAddress)).ToList();

        await Parallel.ForEachAsync(
            summaries,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = ct },
            async (summary, token) =>
            {
                try
                {
                    var (activeTime, activeSinceUtc) = await ComputeActiveTimeAndStartAsync(witClient, summary.Id, token);
                    summary.ActiveHours = activeTime.TotalHours;
                    summary.ActiveSinceUtc = activeSinceUtc;

                    if (summary.ParentId.HasValue)
                    {
                        var parent = await witClient.GetWorkItemAsync(summary.ParentId.Value, fields: ["System.Title"], cancellationToken: token);
                        summary.ParentTitle = GetFieldString(parent, "System.Title");
                    }
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Could not enrich active task #{WorkItemId}", summary.Id);
                }
            });

        // Oldest activated first (so if 2+ tasks are active, the forgotten previous one is first)
        return summaries
            .OrderBy(s => s.ActiveSinceUtc ?? DateTime.MaxValue)
            .ThenBy(s => s.Id)
            .ToList();
    }

    public async Task<List<WorkItemSummary>> GetNewTasksForUserAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        string userEmail,
        ILogger log,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var escapedEmail = EscapeWiql(userEmail);
        var wiql = new Wiql
        {
            Query = $"SELECT [System.Id] FROM WorkItems WHERE [System.WorkItemType] = 'Task' AND [System.AssignedTo] = '{escapedEmail}' AND [System.State] = 'New' ORDER BY [System.ChangedDate] DESC"
        };

        var queryResult = await witClient.QueryByWiqlAsync(wiql, cancellationToken: ct);
        var ids = queryResult.WorkItems.Select(w => w.Id).Take(25).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var workItems = await GetWorkItemsBatchedAsync(witClient, ids, WorkItemExpand.Relations, ct);
        var lookup = workItems.ToDictionary(w => w.Id!.Value);
        return ids
            .Where(lookup.ContainsKey)
            .Select(id => MapWorkItem(lookup[id], azureDevOpsAddress))
            .ToList();
    }

    public async Task<List<WorkItemSummary>> GetUserBoardItemsAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        string userEmail,
        IEnumerable<string>? projects,
        ILogger log,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var escapedEmail = EscapeWiql(userEmail);
        var projectList = (projects ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => $"'{EscapeWiql(p.Trim())}'")
            .ToList();

        var projectFilter = projectList.Count > 0
            ? $" AND [System.TeamProject] IN ({string.Join(", ", projectList)})"
            : string.Empty;

        var wiql = new Wiql
        {
            Query = $"SELECT [System.Id] FROM WorkItems WHERE [System.WorkItemType] IN ('User Story', 'Bug') AND [System.AssignedTo] = '{escapedEmail}' AND [System.State] NOT IN ('Closed', 'Removed'){projectFilter} ORDER BY [System.ChangedDate] DESC"
        };

        var queryResult = await witClient.QueryByWiqlAsync(wiql, cancellationToken: ct);
        var ids = queryResult.WorkItems.Select(w => w.Id).Take(60).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var items = await GetWorkItemsBatchedAsync(witClient, ids, WorkItemExpand.Relations, ct);
        var summaries = items.Select(w => MapWorkItem(w, azureDevOpsAddress)).ToList();

        // Collect all child task IDs to hydrate in a single batched call
        var childIdMap = new Dictionary<int, List<int>>();
        var allChildIds = new HashSet<int>();
        foreach (var item in items)
        {
            var childIds = ExtractChildIds(item);
            if (item.Id.HasValue && childIds.Count > 0)
            {
                childIdMap[item.Id.Value] = childIds;
                foreach (var cid in childIds)
                {
                    allChildIds.Add(cid);
                }
            }
        }

        if (allChildIds.Count > 0)
        {
            var childItems = await GetWorkItemsBatchedAsync(witClient, allChildIds.ToList(), WorkItemExpand.Fields, ct);
            var childLookup = childItems
                .Where(c => c.Id.HasValue)
                .ToDictionary(c => c.Id!.Value, c => MapWorkItem(c, azureDevOpsAddress));

            foreach (var summary in summaries)
            {
                if (childIdMap.TryGetValue(summary.Id, out var cids))
                {
                    summary.Children = cids
                        .Where(childLookup.ContainsKey)
                        .Select(cid => childLookup[cid])
                        .OrderBy(c => c.State == "Active" ? 0 : c.State == "New" ? 1 : 2)
                        .ThenByDescending(c => c.Id)
                        .ToList();
                }
            }
        }

        return summaries;
    }

    public async Task<List<WorkItemSummary>> GetSharedQueryItemsAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        string project,
        string queryPath,
        ILogger log,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var queryItem = await witClient.GetQueryAsync(project, queryPath, cancellationToken: ct);
        var result = await witClient.QueryByIdAsync(project, queryItem.Id, cancellationToken: ct);

        var ids = result.WorkItems?.Select(w => w.Id).Distinct().Take(150).ToList() ?? [];
        if (ids.Count == 0 && result.WorkItemRelations != null)
        {
            ids = result.WorkItemRelations
                .Where(r => r.Target != null)
                .Select(r => r.Target.Id)
                .Distinct()
                .Take(150)
                .ToList();
        }

        if (ids.Count == 0)
        {
            return [];
        }

        var items = await GetWorkItemsBatchedAsync(witClient, ids, WorkItemExpand.Relations, ct);
        var lookup = items.Where(w => w.Id.HasValue).ToDictionary(w => w.Id!.Value);

        return ids
            .Where(lookup.ContainsKey)
            .Select(id => MapWorkItem(lookup[id], azureDevOpsAddress))
            .ToList();
    }

    public async Task<BoardColumnMoveResult> MoveToBoardColumnAsync(
        VssConnection connection,
        string project,
        string team,
        int workItemId,
        string targetColumn,
        ILogger log,
        CancellationToken ct = default)
    {
        var workClient = await connection.GetClientAsync<WorkHttpClient>(ct);
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);

        var teamContext = new TeamContext(project, team);
        var boards = await workClient.GetBoardsAsync(teamContext, cancellationToken: ct);

        Board? matchingBoard = null;
        BoardColumn? matchingColumn = null;

        foreach (var boardRef in boards)
        {
            var board = await workClient.GetBoardAsync(teamContext, boardRef.Id.ToString(), cancellationToken: ct);
            var col = board.Columns?.FirstOrDefault(c =>
                string.Equals(c.Name, targetColumn, StringComparison.OrdinalIgnoreCase));

            if (col != null)
            {
                matchingBoard = board;
                matchingColumn = col;
                break;
            }
        }

        if (matchingBoard == null || matchingColumn == null || string.IsNullOrWhiteSpace(matchingBoard.Fields?.ColumnField?.ReferenceName))
        {
            return new BoardColumnMoveResult
            {
                WorkItemId = workItemId,
                TargetColumn = targetColumn,
                Success = false,
                Message = $"Column '{targetColumn}' was not found on any board for team '{team}' in project '{project}'."
            };
        }

        var columnFieldName = matchingBoard.Fields.ColumnField.ReferenceName;
        var patch = new JsonPatchDocument
        {
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = $"/fields/{columnFieldName}",
                Value = matchingColumn.Name
            }
        };

        // Ensure State matches the target column's allowed state mapping for this work item type
        var currentItem = await witClient.GetWorkItemAsync(workItemId, fields: ["System.WorkItemType", "System.State"], cancellationToken: ct);
        var wiType = GetFieldString(currentItem, "System.WorkItemType");
        var currentState = GetFieldString(currentItem, "System.State");

        if (matchingColumn.StateMappings != null
            && !string.IsNullOrWhiteSpace(wiType)
            && matchingColumn.StateMappings.TryGetValue(wiType, out var mappedState)
            && !string.IsNullOrWhiteSpace(mappedState)
            && !string.Equals(currentState, mappedState, StringComparison.OrdinalIgnoreCase))
        {
            patch.Add(new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.State",
                Value = mappedState
            });
        }

        await witClient.UpdateWorkItemAsync(patch, workItemId, cancellationToken: ct);

        return new BoardColumnMoveResult
        {
            WorkItemId = workItemId,
            BoardName = matchingBoard.Name,
            ColumnFieldName = columnFieldName,
            TargetColumn = matchingColumn.Name,
            Success = true,
            Message = $"Moved #{workItemId} to '{matchingColumn.Name}' on board '{matchingBoard.Name}'."
        };
    }

    public async Task<double> GetTodayCompletedHoursAsync(
        VssConnection connection,
        string userEmail,
        DateTime localDate,
        ILogger log,
        CancellationToken ct = default)
    {
        var witClient = await connection.GetClientAsync<WorkItemTrackingHttpClient>(ct);
        var escapedEmail = EscapeWiql(userEmail);
        var dateStart = localDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var wiql = new Wiql
        {
            Query = $"SELECT [System.Id] FROM WorkItems WHERE [System.WorkItemType] = 'Task' AND [System.AssignedTo] = '{escapedEmail}' AND [System.State] = 'Closed' AND [Microsoft.VSTS.Common.ClosedDate] >= '{dateStart}'"
        };

        var queryResult = await witClient.QueryByWiqlAsync(wiql, cancellationToken: ct);
        var ids = queryResult.WorkItems.Select(w => w.Id).ToList();
        if (ids.Count == 0)
        {
            return 0;
        }

        var items = await GetWorkItemsBatchedAsync(witClient, ids, WorkItemExpand.Fields, ct);
        double total = 0;
        foreach (var item in items)
        {
            var closedDate = GetFieldDateTime(item, "Microsoft.VSTS.Common.ClosedDate")
                             ?? GetFieldDateTime(item, "System.ChangedDate");
            if (closedDate.HasValue && closedDate.Value.ToLocalTime().Date == localDate.Date)
            {
                total += GetFieldDouble(item, "Microsoft.VSTS.Scheduling.CompletedWork") ?? 0;
            }
        }

        return Math.Round(total, 2);
    }

    public async Task<List<PrDetailedInfo>> GetDetailedPullRequestsAsync(
        VssConnection connection,
        string azureDevOpsAddress,
        string userEmail,
        IEnumerable<string> projectNames,
        bool includeReviewing,
        ILogger log,
        CancellationToken ct = default)
    {
        var gitClient = await connection.GetClientAsync<GitHttpClient>(ct);
        var projects = (projectNames ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var criteria = new GitPullRequestSearchCriteria
        {
            Status = PullRequestStatus.Active
        };

        var rawPrs = new List<GitPullRequest>();
        if (projects.Count == 0)
        {
            rawPrs.AddRange(await gitClient.GetPullRequestsByProjectAsync(project: null, searchCriteria: criteria, cancellationToken: ct));
        }
        else
        {
            var batches = await Task.WhenAll(projects.Select(p =>
                gitClient.GetPullRequestsByProjectAsync(project: p, searchCriteria: criteria, cancellationToken: ct)));
            foreach (var batch in batches)
            {
                rawPrs.AddRange(batch);
            }
        }

        var filtered = rawPrs
            .Where(pr =>
            {
                var isCreator = string.Equals(pr.CreatedBy?.UniqueName, userEmail, StringComparison.OrdinalIgnoreCase);
                var isReviewer = includeReviewing
                    && (pr.Reviewers?.Any(r => string.Equals(r.UniqueName, userEmail, StringComparison.OrdinalIgnoreCase)) ?? false);
                return isCreator || isReviewer;
            })
            .ToList();

        var results = filtered.Select(pr =>
        {
            var projectName = pr.Repository?.ProjectReference?.Name ?? string.Empty;
            var repoName = pr.Repository?.Name ?? string.Empty;
            var (approvalStatus, approvedCount, reviewerCount, pendingReviewers) = PrThreadAnalyzer.AnalyzeReviewers(pr.Reviewers);

            return new PrDetailedInfo
            {
                Id = pr.PullRequestId,
                Title = pr.Title ?? string.Empty,
                Project = projectName,
                Repository = repoName,
                RepositoryId = pr.Repository?.Id ?? Guid.Empty,
                WebUrl = TryGetPrWebUrl(pr) ?? BuildPrWebUrl(azureDevOpsAddress, projectName, repoName, pr.PullRequestId),
                CreationDateUtc = pr.CreationDate.ToUniversalTime(),
                CreatedBy = pr.CreatedBy?.DisplayName,
                CreatedByEmail = pr.CreatedBy?.UniqueName,
                IsDraft = pr.IsDraft ?? false,
                MergeStatus = pr.MergeStatus.ToString(),
                HasMergeConflicts = pr.MergeStatus == PullRequestAsyncStatus.Conflicts,
                ApprovalStatus = approvalStatus,
                ApprovedCount = approvedCount,
                ReviewerCount = reviewerCount,
                PendingReviewers = pendingReviewers,
                IsCreatedByMe = string.Equals(pr.CreatedBy?.UniqueName, userEmail, StringComparison.OrdinalIgnoreCase),
                IsAssignedToMeAsReviewer = pr.Reviewers?.Any(r => string.Equals(r.UniqueName, userEmail, StringComparison.OrdinalIgnoreCase)) ?? false
            };
        }).ToList();

        // Enrich threads (Sonar, Copilot, unresolved comments) and linked work items in parallel
        await Parallel.ForEachAsync(
            results,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = ct },
            async (pr, token) =>
            {
                if (pr.RepositoryId == Guid.Empty) return;

                try
                {
                    var threadsTask = gitClient.GetThreadsAsync(pr.RepositoryId, pr.Id, cancellationToken: token);
                    var workItemsTask = gitClient.GetPullRequestWorkItemRefsAsync(pr.RepositoryId, pr.Id, cancellationToken: token);
                    await Task.WhenAll(threadsTask, workItemsTask);

                    var (activeTotal, sonarCount, copilotCount, humanCount) = PrThreadAnalyzer.AnalyzeThreads(threadsTask.Result);
                    pr.ActiveThreadsCount = activeTotal;
                    pr.SonarCommentsCount = sonarCount;
                    pr.CopilotCommentsCount = copilotCount;
                    pr.HumanCommentsCount = humanCount;

                    pr.LinkedWorkItemIds = workItemsTask.Result
                        .Select(r => int.TryParse(r.Id, out var id) ? id : 0)
                        .Where(id => id > 0)
                        .ToList();
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Could not load threads/work items for PR #{PrId}", pr.Id);
                }
            });

        return results
            .OrderByDescending(p => p.IsReadyToMerge)
            .ThenByDescending(p => p.ApprovalStatus == PrApprovalStatus.Approved)
            .ThenByDescending(p => p.CreationDateUtc)
            .ToList();
    }

    private static async Task<WorkItem> SetWorkItemStateAsync(
        WorkItemTrackingHttpClient witClient,
        int workItemId,
        string newState,
        CancellationToken ct)
    {
        var patch = new JsonPatchDocument
        {
            new JsonPatchOperation
            {
                Operation = Operation.Add,
                Path = "/fields/System.State",
                Value = newState
            }
        };

        return await witClient.UpdateWorkItemAsync(patch, workItemId, expand: WorkItemExpand.Relations, cancellationToken: ct);
    }

    private static async Task<(TimeSpan ActiveTime, DateTime? LastActiveStartUtc)> ComputeActiveTimeAndStartAsync(
        WorkItemTrackingHttpClient witClient,
        int workItemId,
        CancellationToken ct)
    {
        var updates = await witClient.GetUpdatesAsync(workItemId, cancellationToken: ct);
        DateTime? activeStart = null;
        DateTime? lastActiveStart = null;
        var activeTime = TimeSpan.Zero;

        foreach (var update in updates)
        {
            if (update.Fields == null || !update.Fields.TryGetValue("System.State", out var stateField))
            {
                continue;
            }

            var newState = stateField.NewValue?.ToString();
            var changedDate = update.Fields.TryGetValue("System.ChangedDate", out var dateField) && dateField.NewValue is DateTime dt
                ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
                : (DateTime?)null;

            if (string.Equals(newState, "Active", StringComparison.OrdinalIgnoreCase) && changedDate.HasValue)
            {
                activeStart = changedDate.Value;
                lastActiveStart = changedDate.Value;
            }
            else if (activeStart.HasValue && !string.Equals(newState, "Active", StringComparison.OrdinalIgnoreCase) && changedDate.HasValue)
            {
                activeTime = activeTime.Add(changedDate.Value - activeStart.Value);
                activeStart = null;
            }
        }

        if (activeStart.HasValue)
        {
            activeTime = activeTime.Add(DateTime.UtcNow - activeStart.Value);
        }

        return (activeTime, lastActiveStart);
    }

    private static async Task<IList<WorkItem>> GetWorkItemsBatchedAsync(
        WorkItemTrackingHttpClient witClient,
        List<int> ids,
        WorkItemExpand expand,
        CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        if (ids.Count <= BatchSize)
        {
            return await witClient.GetWorkItemsAsync(ids, expand: expand, cancellationToken: ct);
        }

        var chunks = ids.Chunk(BatchSize).ToList();
        var tasks = chunks.Select(chunk => witClient.GetWorkItemsAsync(chunk, expand: expand, cancellationToken: ct));
        var results = await Task.WhenAll(tasks);
        return results.SelectMany(r => r).ToList();
    }

    private static WorkItemSummary MapWorkItem(WorkItem item, string azureDevOpsAddress)
    {
        var id = item.Id.GetValueOrDefault();
        var project = GetFieldString(item, "System.TeamProject");
        var tagsRaw = GetFieldString(item, "System.Tags");
        var tags = string.IsNullOrWhiteSpace(tagsRaw)
            ? []
            : tagsRaw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        string? assignedDisplay = null;
        string? assignedEmail = null;
        if (item.Fields != null && item.Fields.TryGetValue("System.AssignedTo", out var assignedObj) && assignedObj != null)
        {
            if (assignedObj is IdentityRef identity)
            {
                assignedDisplay = identity.DisplayName;
                assignedEmail = identity.UniqueName;
            }
            else
            {
                assignedDisplay = assignedObj.ToString();
                assignedEmail = assignedDisplay;
            }
        }

        int? parentId = null;
        var parentRel = item.Relations?.FirstOrDefault(r => r.Rel == "System.LinkTypes.Hierarchy-Reverse");
        if (parentRel?.Url != null && int.TryParse(parentRel.Url.Split('/').Last(), out var parsedParent))
        {
            parentId = parsedParent;
        }

        var linkedPrIds = new List<int>();
        if (item.Relations != null)
        {
            foreach (var rel in item.Relations.Where(r =>
                         r.Rel == "ArtifactLink"
                         && r.Url != null
                         && r.Url.Contains("PullRequestId", StringComparison.OrdinalIgnoreCase)))
            {
                var decoded = Uri.UnescapeDataString(rel.Url);
                var lastSegment = decoded.Split('/').LastOrDefault();
                if (int.TryParse(lastSegment, out var prId))
                {
                    linkedPrIds.Add(prId);
                }
            }
        }

        return new WorkItemSummary
        {
            Id = id,
            Title = GetFieldString(item, "System.Title"),
            WorkItemType = GetFieldString(item, "System.WorkItemType"),
            State = GetFieldString(item, "System.State"),
            Project = project,
            AreaPath = GetFieldString(item, "System.AreaPath"),
            IterationPath = GetFieldString(item, "System.IterationPath"),
            BoardColumn = GetFieldString(item, "System.BoardColumn"),
            Tags = tags,
            AssignedTo = assignedDisplay,
            AssignedToEmail = assignedEmail,
            OriginalEstimate = GetFieldDouble(item, "Microsoft.VSTS.Scheduling.OriginalEstimate"),
            CompletedWork = GetFieldDouble(item, "Microsoft.VSTS.Scheduling.CompletedWork"),
            Activity = GetFieldString(item, "Microsoft.VSTS.Common.Activity"),
            ParentId = parentId,
            WebUrl = BuildWorkItemWebUrl(azureDevOpsAddress, project, id),
            LinkedPullRequestIds = linkedPrIds.Distinct().ToList()
        };
    }

    private static List<int> ExtractChildIds(WorkItem item)
    {
        if (item.Relations == null) return [];
        var list = new List<int>();
        foreach (var rel in item.Relations.Where(r => r.Rel == "System.LinkTypes.Hierarchy-Forward"))
        {
            if (rel.Url != null && int.TryParse(rel.Url.Split('/').Last(), out var childId))
            {
                list.Add(childId);
            }
        }

        return list;
    }

    private static string GetFieldString(WorkItem item, string fieldName) =>
        item.Fields != null && item.Fields.TryGetValue(fieldName, out var val) && val != null
            ? val.ToString() ?? string.Empty
            : string.Empty;

    private static double? GetFieldDouble(WorkItem item, string fieldName)
    {
        if (item.Fields == null || !item.Fields.TryGetValue(fieldName, out var val) || val == null)
        {
            return null;
        }

        return Convert.ToDouble(val, CultureInfo.InvariantCulture);
    }

    private static DateTime? GetFieldDateTime(WorkItem item, string fieldName)
    {
        if (item.Fields == null || !item.Fields.TryGetValue(fieldName, out var val) || val == null)
        {
            return null;
        }

        return val is DateTime dt ? dt : DateTime.TryParse(val.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    private static string EscapeWiql(string value) => value.Replace("'", "''");

    private static string BuildWorkItemWebUrl(string azureDevOpsAddress, string project, int id)
    {
        var orgBase = ExtractOrgBase(azureDevOpsAddress);
        if (string.IsNullOrWhiteSpace(orgBase)) return string.Empty;
        return string.IsNullOrWhiteSpace(project)
            ? $"{orgBase}/_workitems/edit/{id}"
            : $"{orgBase}/{Uri.EscapeDataString(project)}/_workitems/edit/{id}";
    }

    private static string? TryGetPrWebUrl(GitPullRequest pr)
    {
        try
        {
            var links = pr.Links?.Links;
            if (links != null && links.TryGetValue("web", out var webLinkObj) && webLinkObj != null)
            {
                var hrefProp = webLinkObj.GetType().GetProperty("Href");
                return hrefProp?.GetValue(webLinkObj)?.ToString();
            }
        }
        catch
        {
            // Ignore reflection fallback errors
        }

        return null;
    }

    private static string BuildPrWebUrl(string azureDevOpsAddress, string project, string repo, int prId)
    {
        var orgBase = ExtractOrgBase(azureDevOpsAddress);
        if (string.IsNullOrWhiteSpace(orgBase) || string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(repo))
        {
            return string.Empty;
        }

        return $"{orgBase}/{Uri.EscapeDataString(project)}/_git/{Uri.EscapeDataString(repo)}/pullrequest/{prId}";
    }

    private static string ExtractOrgBase(string azureDevOpsAddress)
    {
        if (string.IsNullOrWhiteSpace(azureDevOpsAddress) || !Uri.TryCreate(azureDevOpsAddress, UriKind.Absolute, out var uri))
        {
            return string.Empty;
        }

        if (uri.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length >= 1 ? $"{uri.Scheme}://{uri.Host}/{segments[0]}" : string.Empty;
        }

        return $"{uri.Scheme}://{uri.Host}";
    }
}
