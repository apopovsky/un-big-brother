namespace UnTaskAlert;

public class Config
{
    public string TelegramBotKey { get; set; }
    public string FromEmailAddress { get; set; }
    public string EMailUser { get; set; }
    public string EMailPassword { get; set; }
    public string Smtp { get; set; }
    public int SmtpPort { get; set; } = 587;
    public bool SmtpSSL { get; set; } = true;
    public string AzureDevOpsAddress { get; set; }
    public string AzureDevOpsAccessToken { get; set; }
    public string PatEncryptionKey { get; set; }
    public string DefaultSharedQuery { get; set; }
    public string DefaultBoardTeam { get; set; }
    public string CosmosDbConnectionString { get; set; }
    public bool UseLocalJsonDb { get; set; }
    public string LocalJsonDbPath { get; set; }
    public string EmailDomain { get; set; }
}