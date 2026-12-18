using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using UnTaskAlert;
using UnTaskAlert.Commands.Workflow;
using UnTaskAlert.Core.Services;
using UnTaskAlert.Functions;

var host = new HostBuilder()
    .ConfigureFunctionsWebApplication()
    .ConfigureServices(Configure)
    .Build();

await host.RunAsync();

static void Configure(HostBuilderContext context, IServiceCollection services)
{
    services.AddLogging(builder => builder.AddDebug().AddConsole());
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton<IAzureDevOpsConnectionProvider, AzureDevOpsConnectionProvider>();
    services.AddSingleton<ICosmosContainerProvider, CosmosContainerProvider>();

    services.AddTransient<IMonitoringService, MonitoringService>();
    services.AddTransient<IReportingService, ReportingService>();
    services.AddTransient<INotifier, TelegramNotifier>();
    services.AddTransient<IMailSender, MailSender>();
    services.AddTransient<IBacklogAccessor, BacklogAccessor>();
    services.AddTransient<IPrAccessor, PrAccessor>();
    services.AddTransient<IQueryBuilder, QueryBuilder>();
    services.AddTransient<ICommandProcessor, CommandProcessor>();
    services.AddTransient<ITelegramBotProvider, TelegramBotProvider>();
    services.AddTransient<IPinGenerator, PinGenerator>();
    services.AddTransient<IWorkItemActionService, WorkItemActionService>();
    services.AddTransient<ISubscriberTokenResolver, SubscriberTokenResolver>();
    services.AddSingleton<IPatProtector>(provider =>
        new AesGcmPatProtector(provider.GetRequiredService<IOptions<Config>>().Value.PatEncryptionKey));

    // Register command workflows in priority order (note: /pr before /prapproval is handled by exact match)
    services.AddTransient<CommandWorkflow, HelpWorkflow>();
    services.AddTransient<CommandWorkflow, SnoozeAlertWorkflow>();
    services.AddTransient<CommandWorkflow, SetSettingsWorkflow>();
    services.AddTransient<CommandWorkflow, SetPatWorkflow>();
    services.AddTransient<CommandWorkflow, ActiveWorkflow>();
    services.AddTransient<CommandWorkflow, CloseTaskWorkflow>();
    services.AddTransient<CommandWorkflow, StartTaskWorkflow>();
    services.AddTransient<CommandWorkflow, NewTaskWorkflow>();
    services.AddTransient<CommandWorkflow, PullRequestsWorkflow>();
    services.AddTransient<CommandWorkflow, PullRequestsApprovalWorkflow>();
    services.AddTransient<CommandWorkflow, StandupWorkflow>();
    services.AddTransient<CommandWorkflow, DayWorkflow>();
    services.AddTransient<CommandWorkflow, WeekWorkflow>();
    services.AddTransient<CommandWorkflow, MonthWorkflow>();
    services.AddTransient<CommandWorkflow, YearWorkflow>();
    services.AddTransient<CommandWorkflow, HealthcheckWorkflow>();
    services.AddTransient<CommandWorkflow, InfoWorkflow>();
    services.AddTransient<CommandWorkflow, AddTimeOff>();
    services.AddTransient<CommandWorkflow, DeleteWorkflow>();
    services.AddTransient<CommandWorkflow, AccountWorkflow>();
    services.AddTransient<CommandWorkflow, StoryInfoWorkflow>();

    services.AddOptions<Config>()
        .Configure<IConfiguration>((settings, configuration) =>
        {
            configuration.Bind(settings);
        });
    services.AddHttpClient();
    services.AddSingleton<ITelegramBotClient>(provider =>
        new TelegramBotClient(
            provider.GetRequiredService<IOptions<Config>>().Value.TelegramBotKey,
            provider.GetRequiredService<IHttpClientFactory>().CreateClient()));
    services.AddHostedService<TelegramBotBackgroundService>();

    services.AddSingleton((s) =>
    {
        var config = s.GetRequiredService<IOptions<Config>>().Value;
        var cosmosClientOptions = new CosmosClientOptions
        {
            SerializerOptions = new CosmosSerializationOptions
            {
                PropertyNamingPolicy = CosmosPropertyNamingPolicy.CamelCase,
                IgnoreNullValues = true,
                Indented = false,
            },
        };
        return new CosmosClient(config.CosmosDbConnectionString, cosmosClientOptions);
    });

    services.AddScoped<IDbAccessor>(s =>
    {
        var config = s.GetRequiredService<IOptions<Config>>().Value;
        return config.UseLocalJsonDb
            ? ActivatorUtilities.CreateInstance<LocalJsonDbAccessor>(s)
            : ActivatorUtilities.CreateInstance<DbAccessor>(s);
    });
}
