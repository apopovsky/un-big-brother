# un-big-brother (`UnTaskAlert`)

Bot de Telegram y Azure Functions (`.NET 10` isolated) que monitorea tareas activas y pull requests en Azure DevOps, envía alertas periódicas y genera reportes de horas trabajadas.

## Características principales

- **Monitoreo automático cada 5 minutos**:
  - Consulta global optimizada en Azure DevOps (con fallback por usuario) y evaluación paralela de suscriptores.
  - Alerta cuando no hay tareas en estado `Active` durante el horario laboral (cooldown de 30 min).
  - Alerta cuando queda una tarea `Active` fuera del horario laboral o en fin de semana (cooldown de 30 min).
  - Alerta cuando hay más de una tarea `Active` al mismo tiempo (cooldown de 10 min).
  - Recordatorios de Pull Requests activos en dos franjas horarias del día laboral.
- **UX interactiva en Telegram**:
  - Mensajes en HTML con barras de progreso, bloques `<blockquote expandable>`, enlaces directos a work items y PRs, y teclados inline (`Snooze 30m`, `Snooze 1h`, `Active`, `Day`, `Week`, `PRs`, `Approval list`).
- **Reportes de tiempo y HTML**:
  - Resúmenes diarios, semanales, mensuales, anuales, standup y healthcheck (con filtro de desviación entre tiempo activo y completado).
  - Adjunto `report_yyyyMMdd_yyyyMMdd.html` ligero y responsive en tema claro (`light`), agrupado por día con subtotales diarios, secciones colapsables, filtro en vivo y ordenamiento por columnas.
- **Verificación de cuenta**:
  - Registro por correo corporativo (`EmailDomain`) con envío de PIN de verificación vía SMTP y persistencia en Azure Cosmos DB.

## Comandos del bot

- **Seguimiento en vivo**: `/active`, `/standup`, `/snooze [min]`
- **Reportes**: `/day [from] [to]`, `/week [from] [to]`, `/month [mes|from] [to]`, `/year [from] [to]`, `/healthcheck [threshold]`, `/storyinfo <id>`
- **Pull Requests**: `/pr`, `/prapproval`
- **Cuenta y configuración**: `/info`, `/setsettings [Key=Val]`, `/addtimeoff <h> [fecha]`, `/email`, `/delete`, `/abort`, `/help` (o `/start`)

## Prerrequisitos y configuración local

- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Azure Functions Core Tools v4](https://learn.microsoft.com/azure/azure-functions/functions-run-local) (opcional para `func start`)
- Instancia o emulador de **Azure Cosmos DB**, bot de **Telegram** (`TelegramBotKey`), servidor **SMTP** y un **PAT de Azure DevOps** con permisos:
  - `Work Items (Read)` (tareas y reportes)
  - `Code (Read)` (comandos y alertas de Pull Requests)

Copia la plantilla de configuración local y completa las claves:

```powershell
Copy-Item src/UnTaskAlert/local.settings.json.Template src/UnTaskAlert/local.settings.json
```

## Compilación, pruebas y ejecución

> Preferir los archivos `.csproj` sobre `UnTaskAlert.sln`.

```powershell
# Compilar
dotnet build src/UnTaskAlert/UnTaskAlert.csproj

# Ejecutar tests unitarios (MSTest)
dotnet test src/UnTaskAlert.Tests/UnTaskAlert.Tests.csproj

# Ejecutar localmente (desde src/UnTaskAlert)
func start
# Alternativa sin Azure Functions Core Tools:
dotnet run --project src/UnTaskAlert/UnTaskAlert.csproj
```

## Documentación adicional

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — Arquitectura detallada, diagramas, catálogo de workflows, modelo de datos en Cosmos DB y configuración.
- [AGENTS.md](AGENTS.md) — Guía operativa, convenciones y checklist para agentes de IA.
