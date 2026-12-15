namespace UnTaskAlert;

public interface IQueryBuilder
{
	string GetActiveWorkItemsQuery(string userName);
	string GetAllActiveWorkItemsQuery();
	string GetWorkItemsByDate(string userName, DateTime @from, DateTime? to);
	string GetActivePullRequestsQuery(string userEmail);
}