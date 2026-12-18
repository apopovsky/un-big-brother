namespace UnTaskAlert.Core.Models;

public class WorkItemSummary
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string WorkItemType { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public string AreaPath { get; set; } = string.Empty;
    public string IterationPath { get; set; } = string.Empty;
    public string BoardColumn { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public string? AssignedTo { get; set; }
    public string? AssignedToEmail { get; set; }
    public double? OriginalEstimate { get; set; }
    public double? CompletedWork { get; set; }
    public string? Activity { get; set; }
    public int? ParentId { get; set; }
    public string? ParentTitle { get; set; }
    public string WebUrl { get; set; } = string.Empty;
    public DateTime? ActiveSinceUtc { get; set; }
    public double ActiveHours { get; set; }
    public List<WorkItemSummary> Children { get; set; } = [];
    public List<int> LinkedPullRequestIds { get; set; } = [];

    public bool IsUnassigned => string.IsNullOrWhiteSpace(AssignedTo) && string.IsNullOrWhiteSpace(AssignedToEmail);
}

public class CreateChildTaskRequest
{
    public int ParentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string AssignedTo { get; set; } = string.Empty;
    public double OriginalEstimate { get; set; }
    public string Activity { get; set; } = "Development";
    public bool ActivateTask { get; set; }
    public bool ActivateParent { get; set; }
}

public class BoardColumnMoveResult
{
    public int WorkItemId { get; set; }
    public string BoardName { get; set; } = string.Empty;
    public string ColumnFieldName { get; set; } = string.Empty;
    public string TargetColumn { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? Message { get; set; }
}
