param(
    [switch]$WithDashboard
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot "ensure-azurite.ps1")

if ($WithDashboard) {
    Write-Host "[Dev] Launching UnTaskAlert.Dashboard in a new window (http://localhost:5180)..."
    Start-Process pwsh -ArgumentList @("-NoExit", "-Command", "dotnet run --project `"$repoRoot\src\UnTaskAlert.Dashboard\UnTaskAlert.Dashboard.csproj`"")
}

Write-Host "[Dev] Starting Azure Functions host (UnTaskAlert)..."
Push-Location (Join-Path $repoRoot "src\UnTaskAlert")
try {
    func start
}
finally {
    Pop-Location
}
