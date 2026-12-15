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

        const string marker = "@Model.WorkItemTimes";
        var startPosition = result.IndexOf(marker, StringComparison.Ordinal);
        if (startPosition >= 0)
        {
            var blockStart = result.IndexOf('{', startPosition);
            var blockEnd = result.IndexOf('}', blockStart);
            var rowTemplate = result.Substring(blockStart + 1, blockEnd - blockStart - 1);

            var rowsBuilder = new StringBuilder();
            foreach (var row in report.WorkItemTimes.OrderBy(w => w.Date).ThenBy(w => w.Id))
            {
                var badgeClass = row.Offset switch
                {
                    > 0.75 => "badge-bad",
                    > 0.25 => "badge-warn",
                    _ => "badge-ok",
                };

                var idHtml = string.IsNullOrWhiteSpace(baseUrl)
                    ? row.Id.ToString(CultureInfo.InvariantCulture)
                    : $"<a target=\"_blank\" rel=\"noopener noreferrer\" href=\"{WebUtility.HtmlEncode(baseUrl + row.Id)}\">#{row.Id}</a>";

                var renderedRow = rowTemplate
                    .Replace("@row.Date", row.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))
                    .Replace("@row.Id", idHtml)
                    .Replace("@row.Title", WebUtility.HtmlEncode(row.Title ?? string.Empty))
                    .Replace("@row.Estimated", row.Estimated.ToString("F2", CultureInfo.InvariantCulture))
                    .Replace("@row.Completed", row.Completed.ToString("F2", CultureInfo.InvariantCulture))
                    .Replace("@row.Active", row.Active.ToString("F2", CultureInfo.InvariantCulture))
                    .Replace("@row.Offset", row.Offset.ToString("P1", CultureInfo.InvariantCulture))
                    .Replace("@row.BadgeClass", badgeClass);

                rowsBuilder.AppendLine(renderedRow);
            }

            result = result.Remove(startPosition, blockEnd - startPosition + 1)
                           .Insert(startPosition, rowsBuilder.ToString());
        }

        return result;
    }
}
