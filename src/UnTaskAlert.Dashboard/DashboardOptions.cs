namespace UnTaskAlert.Dashboard;

public class DashboardOptions
{
    public string AzureDevOpsAddress { get; set; } = string.Empty;
    public string AzureDevOpsAccessToken { get; set; } = string.Empty;
    public string UserEmail { get; set; } = string.Empty;
    public List<string> Projects { get; set; } = [];
    public string DefaultProject { get; set; } = string.Empty;
    public string DefaultTeam { get; set; } = string.Empty;
    public string SharedQueryPath { get; set; } = "Shared Queries/2026 work";
    public double DailyTargetHours { get; set; } = 8.0;
    public string CurrentRelease { get; set; } = string.Empty;
}
