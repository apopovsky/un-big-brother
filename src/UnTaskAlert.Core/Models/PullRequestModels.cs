namespace UnTaskAlert.Core.Models;

public enum PrApprovalStatus
{
    PendingApproval,
    Approved,
    WaitingForAuthor,
    Rejected
}

public class PrDetailedInfo
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public string Repository { get; set; } = string.Empty;
    public Guid RepositoryId { get; set; }
    public string WebUrl { get; set; } = string.Empty;
    public DateTime CreationDateUtc { get; set; }
    public string? CreatedBy { get; set; }
    public string? CreatedByEmail { get; set; }
    public bool IsDraft { get; set; }
    public string MergeStatus { get; set; } = string.Empty;
    public bool HasMergeConflicts { get; set; }
    public PrApprovalStatus ApprovalStatus { get; set; }
    public int ApprovedCount { get; set; }
    public int ReviewerCount { get; set; }
    public List<string> PendingReviewers { get; set; } = [];
    public int ActiveThreadsCount { get; set; }
    public int SonarCommentsCount { get; set; }
    public int CopilotCommentsCount { get; set; }
    public int HumanCommentsCount { get; set; }
    public List<int> LinkedWorkItemIds { get; set; } = [];
    public bool IsCreatedByMe { get; set; }
    public bool IsAssignedToMeAsReviewer { get; set; }

    public bool IsReadyToMerge =>
        !IsDraft
        && ApprovalStatus == PrApprovalStatus.Approved
        && !HasMergeConflicts
        && ActiveThreadsCount == 0;
}

public class DailyHoursProgress
{
    public double DailyTargetHours { get; set; }
    public double TimeOffHours { get; set; }
    public double EffectiveTargetHours => Math.Max(0, DailyTargetHours - TimeOffHours);
    public double CompletedHours { get; set; }
    public double RemainingHours => Math.Max(0, EffectiveTargetHours - CompletedHours);
}

public class CloseHoursSuggestions
{
    public double RawActiveHours { get; set; }
    public double RoundDownQuarter { get; set; }
    public double RoundUpQuarter { get; set; }
    public double NearestQuarter { get; set; }
    public DailyHoursProgress DailyProgress { get; set; } = new();
    public double? RemainingToTargetQuarter { get; set; }
}
