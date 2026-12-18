using System.Globalization;
using System.Text.RegularExpressions;
using UnTaskAlert.Core.Models;

namespace UnTaskAlert.Core.Services;

public static partial class HoursHelper
{
    public const double QuarterHour = 0.25;

    public static double RoundDownQuarter(double hours)
    {
        if (hours <= 0) return QuarterHour;
        var rounded = Math.Floor(hours * 4.0) / 4.0;
        return rounded < QuarterHour ? QuarterHour : rounded;
    }

    public static double RoundUpQuarter(double hours)
    {
        if (hours <= 0) return QuarterHour;
        return Math.Ceiling(hours * 4.0) / 4.0;
    }

    public static double RoundNearestQuarter(double hours)
    {
        if (hours <= 0) return QuarterHour;
        var rounded = Math.Round(hours * 4.0, MidpointRounding.AwayFromZero) / 4.0;
        return rounded < QuarterHour ? QuarterHour : rounded;
    }

    public static bool TryParseHours(string? input, out double hours)
    {
        hours = 0;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var normalized = input.Trim().TrimEnd('h', 'H').Replace(',', '.');
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed <= 0 || parsed > 24)
        {
            return false;
        }

        hours = Math.Round(parsed, 2);
        return true;
    }

    public static CloseHoursSuggestions BuildCloseSuggestions(
        double rawActiveHours,
        double todayCompletedHours,
        double dailyTargetHours,
        double todayTimeOffHours)
    {
        var down = RoundDownQuarter(rawActiveHours);
        var up = RoundUpQuarter(rawActiveHours);
        if (Math.Abs(down - up) < 0.001)
        {
            up = down + QuarterHour;
        }

        var nearest = RoundNearestQuarter(rawActiveHours);
        var progress = new DailyHoursProgress
        {
            DailyTargetHours = dailyTargetHours > 0 ? dailyTargetHours : 8.0,
            TimeOffHours = Math.Max(0, todayTimeOffHours),
            CompletedHours = Math.Max(0, todayCompletedHours)
        };

        double? remainingQuarter = null;
        if (progress.RemainingHours >= QuarterHour)
        {
            var candidate = RoundNearestQuarter(progress.RemainingHours);
            if (candidate > 0 && candidate <= 12)
            {
                remainingQuarter = candidate;
            }
        }

        return new CloseHoursSuggestions
        {
            RawActiveHours = rawActiveHours,
            RoundDownQuarter = down,
            RoundUpQuarter = up,
            NearestQuarter = nearest,
            DailyProgress = progress,
            RemainingToTargetQuarter = remainingQuarter
        };
    }

    public static string BuildChildTaskTitle(
        int parentId,
        string? parentWorkItemType,
        string? areaPath,
        string? parentTitle,
        string? customShortTitle = null)
    {
        var prefix = string.Equals(parentWorkItemType, "Bug", StringComparison.OrdinalIgnoreCase)
            ? "Bug"
            : "US";

        var area = ExtractAreaLeaf(areaPath);
        var shortText = !string.IsNullOrWhiteSpace(customShortTitle)
            ? customShortTitle.Trim()
            : CleanParentTitle(parentTitle, area);

        if (shortText.Length > 90)
        {
            shortText = shortText[..90].TrimEnd();
        }

        return string.IsNullOrWhiteSpace(area)
            ? $"{prefix} {parentId} - {shortText}"
            : $"{prefix} {parentId} - {area} - {shortText}";
    }

    public static string ExtractAreaLeaf(string? areaPath)
    {
        if (string.IsNullOrWhiteSpace(areaPath))
        {
            return string.Empty;
        }

        var segments = areaPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 1 ? segments[^1].Trim() : string.Empty;
    }

    private static string CleanParentTitle(string? parentTitle, string area)
    {
        if (string.IsNullOrWhiteSpace(parentTitle))
        {
            return "Development";
        }

        var cleaned = parentTitle.Trim();
        if (!string.IsNullOrWhiteSpace(area))
        {
            // Remove leading "[eAPG] - " or "[eAPG]" if already included in the Area segment
            cleaned = Regex.Replace(
                cleaned,
                $@"^\[{Regex.Escape(area)}\]\s*[-–:]?\s*",
                string.Empty,
                RegexOptions.IgnoreCase);
        }

        return string.IsNullOrWhiteSpace(cleaned) ? parentTitle.Trim() : cleaned;
    }
}
