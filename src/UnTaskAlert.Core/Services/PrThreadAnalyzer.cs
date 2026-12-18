using Microsoft.TeamFoundation.SourceControl.WebApi;
using UnTaskAlert.Core.Models;

namespace UnTaskAlert.Core.Services;

public static class PrThreadAnalyzer
{
    public static (PrApprovalStatus Status, int ApprovedCount, int TotalReviewers, List<string> PendingReviewers) AnalyzeReviewers(
        IEnumerable<IdentityRefWithVote>? reviewers)
    {
        var list = reviewers?.ToList() ?? [];
        if (list.Count == 0)
        {
            return (PrApprovalStatus.PendingApproval, 0, 0, []);
        }

        var approvedCount = list.Count(r => r.Vote >= 5);
        var hasRejected = list.Any(r => r.Vote <= -10);
        var hasWaiting = list.Any(r => r.Vote == -5);

        var pending = list
            .Where(r => r.Vote == 0 && !string.IsNullOrWhiteSpace(r.DisplayName))
            .Select(r => r.DisplayName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var status = hasRejected
            ? PrApprovalStatus.Rejected
            : hasWaiting
                ? PrApprovalStatus.WaitingForAuthor
                : approvedCount > 0 && list.Where(r => r.IsRequired).All(r => r.Vote >= 5)
                    ? PrApprovalStatus.Approved
                    : PrApprovalStatus.PendingApproval;

        return (status, approvedCount, list.Count, pending);
    }

    public static (int ActiveTotal, int SonarCount, int CopilotCount, int HumanCount) AnalyzeThreads(
        IEnumerable<GitPullRequestCommentThread>? threads)
    {
        if (threads == null)
        {
            return (0, 0, 0, 0);
        }

        var activeTotal = 0;
        var sonarCount = 0;
        var copilotCount = 0;
        var humanCount = 0;

        foreach (var thread in threads)
        {
            if (thread == null || thread.IsDeleted)
            {
                continue;
            }

            if (thread.Status is not (CommentThreadStatus.Active or CommentThreadStatus.Pending))
            {
                continue;
            }

            var comments = thread.Comments?
                .Where(c => c != null && !c.IsDeleted && c.CommentType != CommentType.System)
                .ToList();

            if (comments == null || comments.Count == 0)
            {
                continue;
            }

            activeTotal++;
            var first = comments[0];
            var author = first.Author?.DisplayName ?? string.Empty;
            var content = first.Content ?? string.Empty;

            if (IsSonarComment(author, content))
            {
                sonarCount++;
            }
            else if (IsCopilotComment(author, content))
            {
                copilotCount++;
            }
            else
            {
                humanCount++;
            }
        }

        return (activeTotal, sonarCount, copilotCount, humanCount);
    }

    public static bool IsSonarComment(string authorDisplayName, string content) =>
        authorDisplayName.Contains("sonar", StringComparison.OrdinalIgnoreCase)
        || content.Contains("SonarCloud", StringComparison.OrdinalIgnoreCase)
        || content.Contains("SonarQube", StringComparison.OrdinalIgnoreCase);

    public static bool IsCopilotComment(string authorDisplayName, string content) =>
        authorDisplayName.Contains("copilot", StringComparison.OrdinalIgnoreCase)
        || content.Contains("GitHub Copilot", StringComparison.OrdinalIgnoreCase);
}
