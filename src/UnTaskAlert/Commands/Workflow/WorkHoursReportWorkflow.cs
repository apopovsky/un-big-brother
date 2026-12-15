using System.Globalization;
using UnTaskAlert.Models;

namespace UnTaskAlert.Commands.Workflow;

public abstract class WorkHoursReportWorkflow : CommandWorkflow
{
    protected abstract string Command { get; }
    protected abstract DateTime GetDefaultStartDate();

    protected override async Task<WorkflowResult> PerformStep(string input, Subscriber subscriber, long chatId)
    {
        var startDate = GetDefaultStartDate();
        DateTime? endDate = null;

        var strings = input.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (strings.Length > 1 && DateTime.TryParseExact(strings[1],
            DateUtils.AcceptedDateInputFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsedStartDate))
        {
            startDate = parsedStartDate;
        }
        else if (strings.Length > 1 && TryParseMonth(strings[1], out var month))
        {
            startDate = GetStartOfMonth(month);
            endDate = GetEndOfMonth(month);
        }

        if (strings.Length > 2 && DateTime.TryParseExact(strings[2],
        DateUtils.AcceptedDateInputFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsedEndDate))
        {
            endDate = parsedEndDate;
        }
        else if (strings.Length > 2 && TryParseMonth(strings[2], out var month))
        {
            endDate = GetEndOfMonth(month);
        }

        await ReportingService.CreateWorkHoursReport(subscriber,
            Config.AzureDevOpsAddress,
            Config.AzureDevOpsAccessToken,
            startDate,
            Logger,
            endDate);

        return WorkflowResult.Finished;
    }

    protected override bool DoesAccept(string input) => MatchesCommand(input, Command);

    private static bool TryParseMonth(string input, out int month)
    {
        if (int.TryParse(input, out month))
        {
            if (month is >= 1 and <= 12)
            {
                return true;
            }
        }
        else
        {
            var culture = CultureInfo.GetCultureInfo("en-US");
            var monthNames = culture.DateTimeFormat.MonthNames;
            for (var i = 0; i < monthNames.Length; i++)
            {
                if (string.Equals(monthNames[i], input, StringComparison.OrdinalIgnoreCase))
                {
                    month = i + 1;
                    return true;
                }
            }

            culture = CultureInfo.GetCultureInfo("es-ES");
            monthNames = culture.DateTimeFormat.MonthNames;
            for (var i = 0; i < monthNames.Length; i++)
            {
                if (string.Equals(monthNames[i], input, StringComparison.OrdinalIgnoreCase))
                {
                    month = i + 1;
                    return true;
                }
            }
        }

        month = 0;
        return false;
    }

    private static DateTime GetStartOfMonth(int month)
    {
        var today = DateTime.Today;
        var year = today.Year;
        if (month > today.Month)
        {
            year--;
        }
        return new DateTime(year, month, 1);
    }

    private static DateTime GetEndOfMonth(int month)
    {
        var today = DateTime.Today;
        var year = today.Year;
        if (month > today.Month)
        {
            year--;
        }
        var lastDayOfMonth = DateTime.DaysInMonth(year, month);
        return new DateTime(year, month, lastDayOfMonth);
    }
}

public class DayWorkflow : WorkHoursReportWorkflow
{
    protected override string Command => "/day";
    protected override DateTime GetDefaultStartDate() => DateTime.Today;
}

public class WeekWorkflow : WorkHoursReportWorkflow
{
    protected override string Command => "/week";
    protected override DateTime GetDefaultStartDate() => DateUtils.StartOfWeek();
}

public class MonthWorkflow : WorkHoursReportWorkflow
{
    protected override string Command => "/month";
    protected override DateTime GetDefaultStartDate() => DateUtils.StartOfMonth();
}

public class YearWorkflow : WorkHoursReportWorkflow
{
    protected override string Command => "/year";
    protected override DateTime GetDefaultStartDate() => new(DateTime.Today.Year, 1, 1);
}
