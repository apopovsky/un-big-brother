# Arquitectura y Referencia Técnica — un-big-brother (`UnTaskAlert`)

Documento de referencia detallado para agentes. Complementa [AGENTS.md](../AGENTS.md).

## 1. Arquitectura de alto nivel

```mermaid
flowchart LR
    TG["Telegram API"] <-->|"Long Polling\n(Message / CallbackQuery)"| BG["TelegramBotBackgroundService"]
    TG -.->|"Webhook HTTP POST\n(Message / CallbackQuery)"| HTTP["TelegramBotFunction"]
    BG --> CP["CommandProcessor"]
    HTTP --> CP
    CP --> WF["CommandWorkflows\n(IEnumerable<CommandWorkflow>)"]
    WF --> RS["ReportingService"]
    WF --> NOTIF["TelegramNotifier"]
    WF --> MAIL["MailSender (SMTP)"]
    CP --> DB["DbAccessor"]
    DB --> COSMOS["CosmosContainerProvider\n(Cosmos DB)"]

    TIMER["UnTaskAlertFunction\nTimerTrigger: 0 */5 * * * *"] --> MON["MonitoringService"]
    MON --> DB
    MON --> ADOCP["AzureDevOpsConnectionProvider"]
    MON --> BA["BacklogAccessor\n(WIQL / Work Items)"]
    MON --> PRA["PrAccessor\n(GitHttpClient PRs)"]
    MON --> NOTIF

    RS --> ADOCP
    RS --> BA
    RS --> PRA
    RS --> NOTIF
    NOTIF --> REP["StpdReportGenerator\n+ DetailReport.cshtml"]
    BA --> ADO["Azure DevOps"]
    PRA --> ADO
    ADOCP --> ADO
```

### Ciclo de vida DI (`src/UnTaskAlert/Program.cs`)
- **Singletons**: `TimeProvider.System`, `IAzureDevOpsConnectionProvider` (`AzureDevOpsConnectionProvider`), `ICosmosContainerProvider` (`CosmosContainerProvider`), `CosmosClient` (CamelCase, `IgnoreNullValues = true`), `ITelegramBotClient`, `TelegramBotBackgroundService` (`HostedService`).
- **Scoped**: `IDbAccessor` -> `DbAccessor`.
- **Transient**: `IMonitoringService`, `IReportingService`, `INotifier` (`TelegramNotifier`), `IMailSender`, `IBacklogAccessor`, `IPrAccessor`, `IQueryBuilder`, `ICommandProcessor`, `ITelegramBotProvider`, `IPinGenerator`, y todas las implementaciones de `CommandWorkflow` registradas vía `services.AddTransient<CommandWorkflow, ...>()`.
- **Opciones**: `IOptions<Config>` enlazado a la raíz de `IConfiguration`.

## 2. Flujo de comandos de Telegram

1. `TelegramBotBackgroundService` (o `TelegramBotFunction`) recibe un `Update` de tipo `UpdateType.Message` (con texto no vacío) o `UpdateType.CallbackQuery` (con `Data` no vacía).
2. `CommandProcessor.Process`:
   - Si es `CallbackQuery`, responde el callback con `_notifier.AnswerCallbackQuery(callback.Id)` y marca `isCallback = true`.
   - Envía `ChatAction.Typing`.
   - Busca `Subscriber` en Cosmos DB por `chatId.ToString()`. Si no existe, ejecuta `NewUserFlow` (crea `Subscriber` no verificado con PIN aleatorio y activa `AccountWorkflow`).
   - Si `subscriber.ActiveWorkflowName` está poblado y `ActiveWorkflow == null`, intenta restaurar la instancia desde `_workflows` (`IEnumerable<CommandWorkflow>`) mediante `TryRestoreWorkflow(...)` comparando `FullName` con `CurrentStep`, `Data` y `Expiration`. Si expiró (> 5 min por defecto) o no existe, limpia el estado.
   - Si el input empieza con `/abort`, limpia el workflow activo y guarda.
   - Si **no** es `CallbackQuery` y hay workflow activo no expirado, ejecuta `Step(...)` sobre él (los botones inline siempre ejecutan su comando destino directamente sin ser interceptados por un workflow multi-step previo).
   - Si no, recorre `_workflows` en orden de registro y ejecuta el primero cuyo `Accepts(input)` devuelva `true`. Si ninguno coincide, responde amablemente sugiriendo `/help`.
   - Si `subscriber.IsDeleted` es `true` (p. ej. tras `/delete`), retorna sin volver a persistir. De lo contrario, guarda el estado del workflow (o lo limpia si `WorkflowResult.Finished`) llamando a `_dbAccessor.AddOrUpdateSubscriber(...)`.
3. `CommandWorkflow.Step`:
   - Bloquea usuarios no verificados si `IsVerificationRequired == true`.
   - Aplica delay de 2s (`PauseBeforeAnswer`) para usuarios no verificados en workflows públicos (anti brute-force).
   - Intercepta `/cancel` para finalizar el workflow.
   - Captura cualquier excepción y responde `"Something bad happened to the bot :("`.

### Catálogo de workflows registrados (`Program.cs`)

| Orden | Workflow | Comando(s) | Verif. | Multi-step | Descripción |
|---|---|---|---|---|---|
| 1 | `HelpWorkflow` | `/help`, `/start` | No | No | Muestra el catálogo de comandos en HTML y el teclado rápido de navegación. |
| 2 | `SnoozeAlertWorkflow` | `/snooze [min]` | Sí | No | Pausa alertas (default 30 min; `0` reactiva). |
| 3 | `SetSettingsWorkflow` | `/setsettings [Key=Val]` | Sí | Sí (3 pasos) | Configura `Workhours` (`HH:mm-HH:mm` UTC), `HoursPerDay` (int), `Projects` (lista separada por `,`/`;`, o `*`/`all` para limpiar); soporta modo directo `Key=Val`. |
| 4 | `ActiveWorkflow` | `/active` | Sí | No | Lista `Task` en estado `Active` con tiempo activo acumulado y parent User Story. |
| 5 | `PullRequestsWorkflow` | `/pr` | Sí | No | Lista PRs activos creados por el usuario en sus `AzureDevOpsProjects` (requiere proyectos configurados). |
| 6 | `PullRequestsApprovalWorkflow` | `/prapproval` | Sí | No | Genera hasta 20 líneas HTML listas para pedir approval de PRs activos. |
| 7 | `StandupWorkflow` | `/standup` | Sí | No | Reporte detallado (`SendDetailedTimeReport`, sin resumen) desde el día hábil anterior. |
| 8 | `DayWorkflow` | `/day [from] [to]` | Sí | No | Reporte del día (envía detalle de tareas + resumen HTML + `report_*.html`). |
| 9 | `WeekWorkflow` | `/week [from] [to]` | Sí | No | Reporte desde el lunes de la semana actual + días anómalos + `report_*.html`. |
| 10 | `MonthWorkflow` | `/month [from] [to]` | Sí | No | Reporte desde el día 1 del mes (acepta nombre/número de mes en EN/ES) + días anómalos + `report_*.html`. |
| 11 | `YearWorkflow` | `/year [from] [to]` | Sí | No | Reporte desde el 1 de enero del año actual + días anómalos + `report_*.html`. |
| 12 | `HealthcheckWorkflow` | `/healthcheck [threshold]` | Sí | No | Reporte detallado del mes actual filtrando tareas con `Offset >= threshold` (acepta `%` o decimal con `,`/`.` en cultura invariante). |
| 13 | `InfoWorkflow` | `/info` | Sí | No | Muestra configuración actual y lista de `TimeOff` del suscriptor. |
| 14 | `AddTimeOff` | `/addtimeoff <h> [fecha]` o `<fecha> <h>` | Sí | No | Suma o resta (con negativo) horas libres en `Subscriber.TimeOff`. |
| 15 | `DeleteWorkflow` | `/delete` | Sí | Sí (2 pasos) | Pide confirmación (`Y`/`Yes`), elimina al suscriptor en Cosmos DB (`DbAccessor.DeleteIfExists`) y marca `IsDeleted = true`. |
| 16 | `AccountWorkflow` | `/email` | No | Sí (3 pasos) | Valida dominio `Config.EmailDomain`, envía PIN por SMTP y verifica (máx 3 intentos). |
| 17 | `StoryInfoWorkflow` | `/storyinfo <id>` | Sí | No | Consulta una User Story y suma tiempo activo de sus child tasks asignadas al mismo usuario. |

> **Nota sobre `WorkHoursReportWorkflow`**: acepta 1 o 2 argumentos opcionales con fechas en `DateUtils.AcceptedDateInputFormats` (`yyyy.MM.dd`, `yyyyMMdd`, `dd.MM.yyyy`, `dd/MM/yyyy`, `dd-MM-yyyy`, `yyyy-MM-dd`) o mes (1-12, nombre en `en-US` o `es-ES`).

## 3. Monitoreo automático (`UnTaskAlertFunction` + `MonitoringService`)

- **Frecuencia**: cron `0 */5 * * * *` (cada 5 minutos, `RunOnStartup = false`).
- **Precondición por suscriptor**: si `Email` está vacío, `StartWorkingHoursUtc == TimeSpan.Zero` o `EndWorkingHoursUtc == TimeSpan.Zero`, se omite el monitoreo.
- **Consulta global y paralelismo**:
  - `MonitoringService.PerformMonitoringForAll` ejecuta una sola consulta WIQL global (`BacklogAccessor.GetAllActiveWorkItems`) para obtener todas las tareas activas de Azure DevOps y agruparlas por usuario (si falla, hace fallback automático a consultas por suscriptor).
  - Evalúa los suscriptores elegibles en paralelo con `MaxDegreeOfParallelism = 4`.
- **Hidratación perezosa y escrituras sucias**:
  - `GetWorkItemActiveTime` solo se consulta cuando realmente se dispara una alerta que muestra tareas activas (overtime o tareas duplicadas).
  - Solo se persiste en Cosmos DB (`AddOrUpdateSubscriber`) cuando el estado del suscriptor cambió (`isDirty == true`).
- **Snooze**: si `SnoozeAlertsUntil > utcNow`, omite alertas de tareas y de PRs.
- **Cooldown de alertas de tareas**:
  1. **Sin tareas activas en horario laboral** (`IsWeekDay()` y `StartWorkingHoursUtc < UtcNow.TimeOfDay < EndWorkingHoursUtc`): alerta `NoActiveTasksDuringWorkingHours` (cooldown **30 min**).
  2. **Tarea activa fuera de horario laboral** (o fin de semana): alerta `ActiveTaskOutsideOfWorkingHours` (cooldown **30 min**).
  3. **Más de una tarea activa simultáneamente** (`ActiveTaskCount > 1`): alerta `MoreThanSingleTaskIsActive` (cooldown **10 min**, `PauseBetweenDuplicateAlerts`).
- **Recordatorios de PRs activos**:
  - Solo días hábiles dentro del horario laboral, si `AzureDevOpsProjects` no está vacío.
  - Dos ventanas de 1 hora por día:
    - **Slot 1**: `[StartWorkingHoursUtc, StartWorkingHoursUtc + 1h)` -> deduplicado con `LastActivePullRequestsStartSlotAlertUtc`.
    - **Slot 2**: `[StartWorkingHoursUtc + 4h, StartWorkingHoursUtc + 5h)` -> deduplicado con `LastActivePullRequestsMidSlotAlertUtc`.

## 4. Integración con Azure DevOps

- **Autenticación y caché**: `AzureDevOpsConnectionProvider` reutiliza instancias de `VssConnection` por `(url, token)` usando `VssBasicCredential(string.Empty, token)`.
- **Work Items (`BacklogAccessor` + `QueryBuilder`)**:
  - Consulta `[Work Item Type] = 'Task'` ya sea por usuario (`[Assigned To] = '{email}'`) o globalmente (`GetAllActiveWorkItemsQuery`), obteniendo detalles en lotes de hasta 200 IDs.
  - **Cálculo de tiempo activo (`GetWorkItemActiveTime`)**: recorre todas las revisiones (`GetUpdatesAsync`), acumula intervalos desde que `System.State` cambia a `"Active"` hasta que cambia a otro estado; si sigue en `"Active"`, suma `DateTime.UtcNow - activeStart`.
  - **Jerarquía**: `System.LinkTypes.Hierarchy-Reverse` para obtener la User Story padre; `System.LinkTypes.Hierarchy-Forward` para child tasks.
  - **Campos usados en reportes**: `System.Title`, `Microsoft.VSTS.Scheduling.OriginalEstimate`, `Microsoft.VSTS.Scheduling.CompletedWork`, `Microsoft.VSTS.Common.ClosedDate` (fallback `System.ChangedDate`).
  - **Concurrencia**: `ReportingService` consulta métricas de work items y tareas activas en paralelo con `MaxDevOpsConcurrency = 6`.
- **Pull Requests (`PrAccessor`)**:
  - Usa `GitHttpClient.GetPullRequestsByProjectAsync` con `PullRequestStatus.Active` por cada proyecto en `Subscriber.AzureDevOpsProjects` y filtra `CreatedBy.UniqueName == userEmail` (case-insensitive).
  - Resuelve `WebUrl` desde `pr.Links["web"]` o construye `{orgBase}/{project}/_git/{repo}/pullrequest/{id}`.

## 5. Modelo de datos en Cosmos DB

- **Database**: `UnBigBrotherDatabase`
- **Container**: `UnBigBrotherContainer`
- **Partition Key**: `/TelegramId`
- **Inicialización**: `CosmosContainerProvider` crea database y container de forma lazy y thread-safe (`SemaphoreSlim`) en el primer acceso.
- **Serialización**: `CosmosPropertyNamingPolicy.CamelCase`, `IgnoreNullValues = true`.
- **Documento `Subscriber`** (`src/UnTaskAlert/Models/Subscriber.cs`):
  - `TelegramId` -> serializado como `"id"` (`[JsonProperty("id")]`).
  - `Email`, `IsVerified`, `Pin`, `VerificationAttempts`, `IsAdmin`.
  - `StartWorkingHoursUtc`, `EndWorkingHoursUtc`, `HoursPerDay` (default 8).
  - `AzureDevOpsProjects` -> serializado como `"projects"` (`[JsonProperty("projects")]`).
  - Estado de alertas: `SnoozeAlertsUntil`, `LastNoActiveTasksAlert`, `LastActiveTaskOutsideOfWorkingHoursAlert`, `LastMoreThanSingleTaskIsActiveAlert`, `LastActivePullRequestsStartSlotAlertUtc`, `LastActivePullRequestsMidSlotAlertUtc`.
  - Estado de workflow persistido: `ActiveWorkflowName`, `ActiveWorkflowStep`, `ActiveWorkflowExpirationUtc`, `ActiveWorkflowData` (`ActiveWorkflow` e `IsDeleted` tienen `[JsonIgnore]`).
  - `TimeOff`: lista de `{ Date, HoursOff }`.

## 6. Reportes y UX (`ReportingService` + `TelegramNotifier` + `StpdReportGenerator`)

- **Formato unificado en Telegram**: todos los mensajes enriquecidos usan `ParseMode.Html` escapando texto dinámico con `WebUtility.HtmlEncode(...)`, junto con teclados inline (`BuildQuickNavKeyboard`, `BuildAlertActionsKeyboard`, `BuildPrActionsKeyboard`).
- **Reporte estándar (`SendTimeReport`)**:
  1. Envía resumen HTML con barra de progreso visual (`BuildProgressBar`), totales (`Completed`, `Expected - HoursOff`, `Active`, `Estimated`, `Hours off`) y, si abarca más de un día, un bloque colapsable `<blockquote expandable>` agrupado por día (`Breakdown by Day`) con subtotales (`Completed`/`Active`), cantidad de tareas e indicadores `✅`/`🔻`/`🔺` respecto a `HoursPerDay`.
  2. Envía archivo adjunto `report_yyyyMMdd_yyyyMMdd.html` generado por `StpdReportGenerator` leyendo el recurso embebido `UnTaskAlert.Reports.DetailReport.cshtml`: plantilla HTML ligera y responsive en tema claro (`color-scheme: light`), tarjetas KPI, filas agrupadas por día (`@Model.DayGroups`) con subtotales diarios y colapsado, filtro en cliente, ordenamiento por columnas dentro de cada día, codificación HTML y badges (`badge-ok`, `badge-warn`, `badge-bad`) según `Offset` (`> 0.75` rojo, `> 0.25` amarillo).
- **Reporte detallado (`SendDetailedTimeReport`)**: lista HTML agrupada por día con subtotales diarios (`C`/`A` y cantidad de tareas), enlaces a cada work item, emojis de estado (`🟢`/`🟡`/`🔴`), `A`/`C`, resumen opcional y fragmentación automática en mensajes de hasta **3800 caracteres** (`MaxTelegramMessageLength`).

## 7. Configuración (`Config.cs` y App Settings)

| Clave | En `Config.cs` | Uso |
|---|---|---|
| `TelegramBotKey` | Sí | Token del bot de Telegram |
| `AzureDevOpsAddress` | Sí | URL base de organización/proyecto Azure DevOps |
| `AzureDevOpsAccessToken` | Sí | PAT (scopes: `Work Items (Read)`, `Code (Read)`) |
| `CosmosDbConnectionString` | Sí | Connection string de Azure Cosmos DB |
| `EmailDomain` | Sí | Dominio corporativo exigido en `/email` |
| `FromEmailAddress`, `EMailUser`, `EMailPassword`, `Smtp` | Sí | Envío de correo con PIN de verificación |
| `SmtpPort`, `SmtpSSL` | Sí | Enlazados en `Config.cs` (defaults `587` / `true`) y usados en `MailSender.cs` |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | No (Host) | Telemetría en producción (sampling en `host.json`) |
