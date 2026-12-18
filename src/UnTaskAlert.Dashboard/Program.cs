using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.Services.Common;
using Microsoft.VisualStudio.Services.WebApi;
using UnTaskAlert.Core.Models;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Dashboard;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<DashboardOptions>(options =>
{
    builder.Configuration.GetSection("Dashboard").Bind(options);

    // Convenience fallback for local dev: read AzureDevOpsAddress & AzureDevOpsAccessToken from UnTaskAlert/local.settings.json if empty
    if (string.IsNullOrWhiteSpace(options.AzureDevOpsAddress) || string.IsNullOrWhiteSpace(options.AzureDevOpsAccessToken))
    {
        var localSettingsPath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "UnTaskAlert", "local.settings.json"));
        if (File.Exists(localSettingsPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(localSettingsPath));
                if (doc.RootElement.TryGetProperty("Values", out var values))
                {
                    if (string.IsNullOrWhiteSpace(options.AzureDevOpsAddress) && values.TryGetProperty("AzureDevOpsAddress", out var addr))
                    {
                        options.AzureDevOpsAddress = addr.GetString() ?? string.Empty;
                    }

                    if (string.IsNullOrWhiteSpace(options.AzureDevOpsAccessToken) && values.TryGetProperty("AzureDevOpsAccessToken", out var pat))
                    {
                        options.AzureDevOpsAccessToken = pat.GetString() ?? string.Empty;
                    }
                }
            }
            catch
            {
                // Ignore malformed local.settings.json fallback
            }
        }
    }

    // Environment variable overrides
    options.AzureDevOpsAddress = Environment.GetEnvironmentVariable("ADO_ADDRESS") ?? options.AzureDevOpsAddress;
    options.AzureDevOpsAccessToken = Environment.GetEnvironmentVariable("ADO_PAT") ?? options.AzureDevOpsAccessToken;
    options.UserEmail = Environment.GetEnvironmentVariable("ADO_USER_EMAIL") ?? options.UserEmail;
});

builder.Services.AddSingleton<IWorkItemActionService, WorkItemActionService>();
builder.Services.AddSingleton<DashboardConnectionCache>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

static (VssConnection? Connection, IResult? Error) GetConnectionOrError(
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache)
{
    var cfg = opts.Value;
    if (string.IsNullOrWhiteSpace(cfg.AzureDevOpsAddress) || string.IsNullOrWhiteSpace(cfg.AzureDevOpsAccessToken))
    {
        return (null, Results.BadRequest(new { error = "Configure Dashboard:AzureDevOpsAddress and Dashboard:AzureDevOpsAccessToken in appsettings.Development.json (or UnTaskAlert/local.settings.json)." }));
    }

    if (string.IsNullOrWhiteSpace(cfg.UserEmail))
    {
        return (null, Results.BadRequest(new { error = "Configure Dashboard:UserEmail in appsettings.Development.json (or env ADO_USER_EMAIL)." }));
    }

    return (cache.GetOrCreate(cfg.AzureDevOpsAddress, cfg.AzureDevOpsAccessToken), null);
}

app.MapGet("/api/config", (IOptions<DashboardOptions> opts) =>
{
    var cfg = opts.Value;
    return Results.Ok(new
    {
        cfg.UserEmail,
        cfg.DefaultProject,
        cfg.DefaultTeam,
        cfg.SharedQueryPath,
        cfg.DailyTargetHours,
        cfg.CurrentRelease,
        cfg.Projects,
        IsConfigured = !string.IsNullOrWhiteSpace(cfg.AzureDevOpsAddress)
                       && !string.IsNullOrWhiteSpace(cfg.AzureDevOpsAccessToken)
                       && !string.IsNullOrWhiteSpace(cfg.UserEmail)
    });
});

app.MapGet("/api/overview", async (
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    ILogger<Program> logger,
    double? timeOffHours,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var activeTask = ado.GetActiveTasksOrderedByOldestAsync(conn!, cfg.AzureDevOpsAddress, cfg.UserEmail, logger, ct);
    var newTasksTask = ado.GetNewTasksForUserAsync(conn!, cfg.AzureDevOpsAddress, cfg.UserEmail, logger, ct);
    var todayCompletedTask = ado.GetTodayCompletedHoursAsync(conn!, cfg.UserEmail, DateTime.Today, logger, ct);

    await Task.WhenAll(activeTask, newTasksTask, todayCompletedTask);

    var active = activeTask.Result;
    var todayCompleted = todayCompletedTask.Result;
    var off = Math.Max(0, timeOffHours ?? 0);

    var primaryActive = active.FirstOrDefault();
    var suggestions = primaryActive != null
        ? HoursHelper.BuildCloseSuggestions(primaryActive.ActiveHours, todayCompleted, cfg.DailyTargetHours, off)
        : HoursHelper.BuildCloseSuggestions(0, todayCompleted, cfg.DailyTargetHours, off);

    return Results.Ok(new
    {
        ActiveTasks = active,
        NewTasks = newTasksTask.Result,
        DailyProgress = suggestions.DailyProgress,
        CloseSuggestions = primaryActive != null ? suggestions : null
    });
});

app.MapGet("/api/board-items", async (
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var items = await ado.GetUserBoardItemsAsync(conn!, cfg.AzureDevOpsAddress, cfg.UserEmail, cfg.Projects, logger, ct);
    return Results.Ok(items);
});

app.MapGet("/api/pull-requests", async (
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    ILogger<Program> logger,
    bool includeReviewing = true,
    CancellationToken ct = default) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var prs = await ado.GetDetailedPullRequestsAsync(conn!, cfg.AzureDevOpsAddress, cfg.UserEmail, cfg.Projects, includeReviewing, logger, ct);
    return Results.Ok(prs);
});

app.MapGet("/api/backlog", async (
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    ILogger<Program> logger,
    string? project,
    string? queryPath,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var targetProject = !string.IsNullOrWhiteSpace(project) ? project : cfg.DefaultProject;
    var targetQuery = !string.IsNullOrWhiteSpace(queryPath) ? queryPath : cfg.SharedQueryPath;

    if (string.IsNullOrWhiteSpace(targetProject) || string.IsNullOrWhiteSpace(targetQuery))
    {
        return Results.BadRequest(new { error = "Project and SharedQueryPath are required." });
    }

    var items = await ado.GetSharedQueryItemsAsync(conn!, cfg.AzureDevOpsAddress, targetProject, targetQuery, logger, ct);
    return Results.Ok(items);
});

app.MapPost("/api/tasks/close", async (
    CloseTaskApiRequest req,
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var closed = await ado.CloseTaskAsync(conn!, cfg.AzureDevOpsAddress, req.WorkItemId, req.CompletedWorkHours, ct);
    var todayCompleted = await ado.GetTodayCompletedHoursAsync(conn!, cfg.UserEmail, DateTime.Today, logger, ct);
    return Results.Ok(new { Closed = closed, TodayCompletedHours = todayCompleted });
});

app.MapPost("/api/tasks/activate", async (
    ActivateTaskApiRequest req,
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var activated = await ado.ActivateWorkItemAsync(conn!, cfg.AzureDevOpsAddress, req.WorkItemId, req.AlsoActivateParent, ct);
    return Results.Ok(activated);
});

app.MapPost("/api/tasks/create-child", async (
    CreateChildTaskApiRequest req,
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    if (req.AssignParentToMe)
    {
        await ado.AssignWorkItemAsync(conn!, cfg.AzureDevOpsAddress, req.ParentId, cfg.UserEmail, ct);
    }

    var created = await ado.CreateChildTaskAsync(
        conn!,
        cfg.AzureDevOpsAddress,
        new CreateChildTaskRequest
        {
            ParentId = req.ParentId,
            Title = req.Title,
            AssignedTo = cfg.UserEmail,
            OriginalEstimate = req.OriginalEstimate,
            Activity = string.IsNullOrWhiteSpace(req.Activity) ? "Development" : req.Activity,
            ActivateTask = req.ActivateTask,
            ActivateParent = req.ActivateParent
        },
        ct);

    return Results.Ok(created);
});

app.MapPost("/api/workitems/assign", async (
    AssignWorkItemApiRequest req,
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var updated = await ado.AssignWorkItemAsync(conn!, cfg.AzureDevOpsAddress, req.WorkItemId, cfg.UserEmail, ct);
    return Results.Ok(updated);
});

app.MapPost("/api/board/move", async (
    MoveBoardColumnApiRequest req,
    IOptions<DashboardOptions> opts,
    DashboardConnectionCache cache,
    IWorkItemActionService ado,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var (conn, err) = GetConnectionOrError(opts, cache);
    if (err != null) return err;

    var cfg = opts.Value;
    var project = !string.IsNullOrWhiteSpace(req.Project) ? req.Project : cfg.DefaultProject;
    var team = !string.IsNullOrWhiteSpace(req.Team) ? req.Team : cfg.DefaultTeam;
    var result = await ado.MoveToBoardColumnAsync(conn!, project, team, req.WorkItemId, req.TargetColumn, logger, ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.Run();

public sealed class DashboardConnectionCache : IDisposable
{
    private readonly ConcurrentDictionary<(string Url, string Token), VssConnection> _cache = new();

    public VssConnection GetOrCreate(string url, string token) =>
        _cache.GetOrAdd((url, token), static k => new VssConnection(new Uri(k.Url), new VssBasicCredential(string.Empty, k.Token)));

    public void Dispose()
    {
        foreach (var conn in _cache.Values) conn.Dispose();
        _cache.Clear();
    }
}

public record CloseTaskApiRequest(int WorkItemId, double CompletedWorkHours);
public record ActivateTaskApiRequest(int WorkItemId, bool AlsoActivateParent = true);
public record AssignWorkItemApiRequest(int WorkItemId);
public record MoveBoardColumnApiRequest(int WorkItemId, string TargetColumn, string? Project = null, string? Team = null);
public record CreateChildTaskApiRequest(
    int ParentId,
    string Title,
    double OriginalEstimate,
    string? Activity = "Development",
    bool ActivateTask = false,
    bool ActivateParent = false,
    bool AssignParentToMe = false);
