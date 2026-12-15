using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using Flurl;
using UnTaskAlert.Models;

namespace UnTaskAlert.Reports;

/// <summary>
/// Lightweight HTML report generator backed by the embedded DetailReport.cshtml template.
/// </summary>
public class StpdReportGenerator(string devOpsAddress)
{
    private const string ResourceName = "UnTaskAlert.Reports.DetailReport.cshtml";
    private static readonly Lazy<string> TemplateCache = new(LoadTemplate);

    public string GenerateReport(TimeReport timeReport)
    {
        var content = TemplateCache.Value;
        return Render(content, timeReport);
    }

    private static string LoadTemplate()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string Render(string template, TimeReport report)
    {
        var baseUrl = string.IsNullOrWhiteSpace(devOpsAddress)
            ? string.Empty
            : new Url(devOpsAddress).AppendPathSegment("/_workitems/edit/").ToString();

        var result = template
            .Replace("@Model.ReportDate", WebUtility.HtmlEncode(report.ReportDate ?? string.Empty))
            .Replace("@Model.StartDate", report.StartDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))
            .Replace("@Model.EndDate", report.EndDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))
            .Replace("@Model.TotalEstimated", report.TotalEstimated.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("@Model.TotalCompleted", report.TotalCompleted.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("@Model.TotalActive", report.TotalActive.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("@Model.Expected", report.Expected.ToString("F2", CultureInfo.InvariantCulture))
            .Replace("@Model.HoursOff", report.HoursOff.ToString(CultureInfo.InvariantCulture))
            .Replace("@Model.TotalOffset", report.TotalOffset.ToString("P1", CultureInfo.InvariantCulture));

        var dayGroupsHtml = BuildDayGroupsHtml(report, baseUrl);
        return result.Replace("@Model.DayGroups", dayGroupsHtml);
    }

    private static string BuildDayGroupsHtml(TimeReport report, string baseUrl)
    {
        var dayGroups = report.WorkItemTimes
            .GroupBy(w => w.Date.Date)
            .OrderBy(g => g.Key)
            .ToList();

        if (dayGroups.Count == 0)
        {
            return "<tbody><tr><td colspan=\"6\" class=\"empty\">No tasks found for this period.</td></tr></tbody>";
        }

        var sb = new StringBuilder();
        foreach (var group in dayGroups)
        {
            var dayEstimated = group.Sum(x => x.Estimated);
            var dayCompleted = group.Sum(x => x.Completed);
            var dayActive = group.Sum(x => x.Active);
            var dayOffset = dayActive <= 0 ? 0 : Math.Abs((dayActive - dayCompleted) / dayActive);
            var dayBadgeClass = GetBadgeClass(dayOffset);
            var dateLabel = WebUtility.HtmlEncode(group.Key.ToString("ddd dd/MM/yyyy", CultureInfo.InvariantCulture));
            var count = group.Count();
            var taskCountLabel = count == 1 ? "1 task" : $"{count} tasks";

            sb.AppendLine("        <tbody class=\"day-group\">");
            sb.AppendLine("          <tr class=\"day-header\">");
            sb.AppendLine($"            <td colspan=\"2\"><span class=\"caret\">▾</span> <strong>{dateLabel}</strong> <span class=\"day-meta\">({taskCountLabel})</span></td>");
            sb.AppendLine($"            <td class=\"num\"><strong>{dayEstimated.ToString("F2", CultureInfo.InvariantCulture)}</strong></td>");
            sb.AppendLine($"            <td class=\"num\"><strong>{dayCompleted.ToString("F2", CultureInfo.InvariantCulture)}</strong></td>");
            sb.AppendLine($"            <td class=\"num\"><strong>{dayActive.ToString("F2", CultureInfo.InvariantCulture)}</strong></td>");
            sb.AppendLine($"            <td class=\"num\"><span class=\"badge {dayBadgeClass}\">{dayOffset.ToString("P1", CultureInfo.InvariantCulture)}</span></td>");
            sb.AppendLine("          </tr>");

            foreach (var row in group.OrderBy(w => w.Id))
            {
                var badgeClass = GetBadgeClass(row.Offset);
                var idHtml = string.IsNullOrWhiteSpace(baseUrl)
                    ? row.Id.ToString(CultureInfo.InvariantCulture)
                    : $"<a target=\"_blank\" rel=\"noopener noreferrer\" href=\"{WebUtility.HtmlEncode(baseUrl + row.Id)}\">#{row.Id}</a>";

                sb.AppendLine("          <tr class=\"task-row\">");
                sb.AppendLine($"            <td>{idHtml}</td>");
                sb.AppendLine($"            <td>{WebUtility.HtmlEncode(row.Title ?? string.Empty)}</td>");
                sb.AppendLine($"            <td class=\"num\">{row.Estimated.ToString("F2", CultureInfo.InvariantCulture)}</td>");
                sb.AppendLine($"            <td class=\"num\">{row.Completed.ToString("F2", CultureInfo.InvariantCulture)}</td>");
                sb.AppendLine($"            <td class=\"num\">{row.Active.ToString("F2", CultureInfo.InvariantCulture)}</td>");
                sb.AppendLine($"            <td class=\"num\"><span class=\"badge {badgeClass}\">{row.Offset.ToString("P1", CultureInfo.InvariantCulture)}</span></td>");
                sb.AppendLine("          </tr>");
            }

            sb.AppendLine("        </tbody>");
        }

        return sb.ToString();
    }

    private static string GetBadgeClass(double offset) => offset switch
    {
        > 0.75 => "badge-bad",
        > 0.25 => "badge-warn",
        _ => "badge-ok",
    };
}
