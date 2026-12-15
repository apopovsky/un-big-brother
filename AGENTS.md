# AGENTS.md — un-big-brother (`UnTaskAlert`)

Guía operativa para agentes de IA que trabajan en este repositorio.
Para arquitectura detallada, esquemas de datos y flujos completos, ver [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## 1. Resumen del proyecto

- **Qué es**: Bot de Telegram + Azure Functions (`dotnet-isolated`, v4) que monitorea tareas activas y pull requests en Azure DevOps, envía alertas periódicas y genera reportes de horas trabajadas.
- **Stack**: C# / `.NET 10` (`net10.0`), Azure Functions Worker SDK v2, `Telegram.Bot` v22, `Microsoft.Azure.Cosmos` v3, `Microsoft.TeamFoundationServer.Client` v20, `Flurl.Http` v4, `MSTest` v4.
- **Persistencia**: Azure Cosmos DB (`UnBigBrotherDatabase` / `UnBigBrotherContainer`, partition key `/TelegramId`).

## 2. Comandos esenciales (Build, Test, Run)

> **Importante**: Preferir siempre los `.csproj` sobre `UnTaskAlert.sln` porque el `.sln` conserva referencias residuales a `obj\*\net8.0\WorkerExtensions`.

```powershell
# Compilar proyecto principal
dotnet build src/UnTaskAlert/UnTaskAlert.csproj

# Ejecutar suite de tests unitarios (MSTest)
dotnet test src/UnTaskAlert.Tests/UnTaskAlert.Tests.csproj

# Ejecutar localmente (desde src/UnTaskAlert, requiere local.settings.json)
func start
# Alternativa sin Azure Functions Core Tools:
dotnet run --project src/UnTaskAlert/UnTaskAlert.csproj
```

- **Configuración local**: copiar `src/UnTaskAlert/local.settings.json.Template` a `src/UnTaskAlert/local.settings.json` (ignorado en publish) y completar las claves.
- **Estado actual de tests**: 13 tests unitarios (`DateUtilsTests`, `QueryBuilderTests`, `ImprovementsTests`). Priorizar tests puros sin dependencias de red (Azure DevOps / Telegram / Cosmos).

## 3. Mapa rápido del código

| Área | Archivo(s) | Responsabilidad |
|---|---|---|
| Host & DI | `src/UnTaskAlert/Program.cs` | Registro de servicios (`TimeProvider.System`, `IAzureDevOpsConnectionProvider`, `ICosmosContainerProvider`), `Options<Config>`, `CosmosClient`, `ITelegramBotClient`, `TelegramBotBackgroundService` y `CommandWorkflow` (`Transient`) |
| Config | `src/UnTaskAlert/Config.cs`, `src/UnTaskAlert/local.settings.json.Template` | Settings de entorno (Telegram, SMTP incluyendo `SmtpPort`/`SmtpSSL`, Azure DevOps, Cosmos DB) |
| Triggers | `src/UnTaskAlert/Functions/UnTaskAlertFunction.cs` | `TimerTrigger` cada 5 min (`0 */5 * * * *`) -> `IMonitoringService` |
| Triggers | `src/UnTaskAlert/Functions/TelegramBotBackgroundService.cs` | `BackgroundService` de long-polling (borra webhook si existe); maneja `Message` y `CallbackQuery` -> `ICommandProcessor` |
| Triggers | `src/UnTaskAlert/Functions/TelegramBotFunction.cs` | `HttpTrigger` POST (webhook legacy/alternativo); maneja `Message` y `CallbackQuery` -> `ICommandProcessor` |
| Routing | `src/UnTaskAlert/CommandProcessor.cs` | Carga/crea `Subscriber`, restaura workflow activo desde `IEnumerable<CommandWorkflow>`, despacha `/abort`, `CallbackQuery` y comandos |
| Workflows | `src/UnTaskAlert/Commands/Workflow/*.cs` | Comandos del bot heredando de `CommandWorkflow` (17 workflows registrados como `Transient` en `Program.cs`) |
| Monitoreo | `src/UnTaskAlert/MonitoringService.cs` | Consulta WIQL global con fallback por usuario, evaluación paralela y reglas de alertas (sin actividad, overtime, >1 tarea, PR reminders) |
| Reportes | `src/UnTaskAlert/ReportingService.cs`, `src/UnTaskAlert/Reports/StpdReportGenerator.cs`, `src/UnTaskAlert/Reports/DetailReport.cshtml` | Cálculo de métricas de tiempo y generación de HTML responsive desde recurso embebido |
| Azure DevOps | `src/UnTaskAlert/BacklogAccessor.cs`, `src/UnTaskAlert/QueryBuilder.cs`, `src/UnTaskAlert/PrAccessor.cs`, `src/UnTaskAlert/AzureDevOpsConnectionProvider.cs` | Consultas WIQL de `Task` (por usuario y global), historial `Active`, jerarquía User Story, PRs Git y caché de `VssConnection` |
| Persistencia | `src/UnTaskAlert/DbAccessor.cs`, `src/UnTaskAlert/Models/Subscriber.cs` | `CosmosContainerProvider` (init async lazy) y CRUD/borrado de suscriptores en Cosmos DB |
| Salida | `src/UnTaskAlert/TelegramNotifier.cs`, `src/UnTaskAlert/MailSender.cs` | Mensajes/documentos Telegram (`ParseMode.Html`, teclados inline, chunking) y envío de PIN por SMTP |
| Utilidades | `src/UnTaskAlert/DateUtils.cs`, `src/UnTaskAlert/Common/HelperExtensions.cs`, `src/UnTaskAlert/Common/Arg.cs` | Formatos de fecha, días hábiles, `MaskEmail()`, validación de argumentos |

## 4. Cómo agregar o modificar un comando/workflow

1. Crear clase en `src/UnTaskAlert/Commands/Workflow/` heredando de `CommandWorkflow`.
2. Implementar:
   - `DoesAccept(string input)` usando `MatchesCommand(input, "/comando")` para evitar colisiones de prefijos (p. ej., `/pr` vs `/prapproval`) y soportar menciones `@BotName`.
   - `PerformStep(string input, Subscriber subscriber, long chatId)` devolviendo `WorkflowResult.Finished` o `WorkflowResult.Continue`.
   - Sobrescribir `InjectDependencies(IServiceProvider serviceProvider)` solo si necesita servicios adicionales además de `Logger`, `Notifier`, `ReportingService` y `Config`.
   - Sobrescribir `IsVerificationRequired => false` solo si debe funcionar sin cuenta verificada.
3. **Registrar el workflow en UN solo lugar** dentro de `src/UnTaskAlert/Program.cs`:
   - `services.AddTransient<CommandWorkflow, NuevoWorkflow>();` (en el orden de prioridad deseado). `CommandProcessor` resuelve y restaura workflows automáticamente desde `IEnumerable<CommandWorkflow>`.
4. **Si es multi-step**:
   - Usar únicamente `CurrentStep`, `Data` (string) y `Expiration` (default 5 min).
   - **Nunca** serializar la instancia del workflow (`Subscriber.ActiveWorkflow` tiene `[JsonIgnore]`).
5. Si el comando es visible al usuario, actualizar también `src/botfather_help.txt` y `TelegramNotifier.Instruction(...)`.
6. Agregar tests unitarios en `src/UnTaskAlert.Tests/` para parsing de argumentos, fechas y ramificaciones.

## 5. Convenciones y reglas obligatorias

- **Target Framework**: mantener `net10.0` (no bajar ni cambiar modelo isolated worker).
- **Nullability**: `UnTaskAlert.csproj` tiene `<Nullable>disable</Nullable>`, mientras que `UnTaskAlert.Tests.csproj` tiene `<Nullable>enable</Nullable>`. Respetar la configuración de cada proyecto.
- **Seguridad y logging (PII/secretos)**:
  - No loguear tokens, passwords, PINs, payloads completos de Telegram ni emails sin enmascarar (usar `HelperExtensions.MaskEmail()`).
  - Producción usa Application Insights (`APPLICATIONINSIGHTS_CONNECTION_STRING` + sampling en `host.json`); local loguea a consola.
- **Cambios de configuración**: si se agrega una propiedad en `Config.cs`, agregarla también en `src/UnTaskAlert/local.settings.json.Template`.
- **Telegram HTML**: el formato está estandarizado en `ParseMode.Html`. Escapar siempre todo texto dinámico (títulos de tareas/PRs, repos, emails, URLs dinámicas) con `WebUtility.HtmlEncode(...)` y nunca insertar texto de usuario o Azure DevOps sin escapar.

## 6. Trampas conocidas y deuda técnica (leer antes de editar)

- **Polling borra el webhook**: `Program.cs` registra siempre `TelegramBotBackgroundService`, que al iniciar llama a `DeleteWebhook` si detecta un webhook activo y cambia a long-polling. Si trabajas en `TelegramBotFunction` (HTTP webhook), ten en cuenta este comportamiento.
- **DI Scoped en BackgroundService**: `IDbAccessor` está registrado como `Scoped`. Desde `TelegramBotBackgroundService` (singleton) siempre resolver servicios dentro de un `using var scope = _serviceScopeFactory.CreateScope();`.
- **Mezcla Local vs UTC en fechas**: `MonitoringService` opera en UTC (`StartWorkingHoursUtc`/`EndWorkingHoursUtc`), pero `DateUtils` y `WorkHoursReportWorkflow` usan `DateTime.Today` / `DateTime.Now` (mientras que `ReportingService.GetTimeReport` usa `DateTime.UtcNow.Date` como `endDate` por defecto). No asumir UTC uniforme sin verificar cada llamada.
- **Motor HTML custom**: `StpdReportGenerator` no usa Razor; hace reemplazo por tokens `@Model.*` y `@Model.DayGroups` (agrupado por día con subtotales diarios y tema claro) en el recurso embebido `UnTaskAlert.Reports.DetailReport.cshtml`.
- **Scope del PAT de Azure DevOps**: `AzureDevOpsAccessToken` requiere `Work Items (Read)` para tareas/reportes y `Code (Read)` para comandos/alertas de PRs.

## 7. Checklist antes de entregar cambios

1. `dotnet build src/UnTaskAlert/UnTaskAlert.csproj` compila sin errores.
2. `dotnet test src/UnTaskAlert.Tests/UnTaskAlert.Tests.csproj` pasa todos los tests.
3. Si se agregó un workflow: está registrado en `Program.cs` como `services.AddTransient<CommandWorkflow, ...>()`.
4. No se expone PII/secretos en logs nuevos.
5. Si se agregaron settings: `local.settings.json.Template` actualizado.
