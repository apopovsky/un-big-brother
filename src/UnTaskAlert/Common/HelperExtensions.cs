namespace UnTaskAlert.Common;

public static class HelperExtensions
{
    public static string MaskEmail(this string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        var at = email.IndexOf('@');
        if (at <= 1)
        {
            return "***";
        }

        return $"{email[0]}***{email[at..]}";
    }

    public static bool IsWeekend(this DateTime date) =>
        date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    public static bool IsWeekDay(this DateTime dateTime) =>
        dateTime.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
}
