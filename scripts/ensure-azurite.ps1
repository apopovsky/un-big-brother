param(
    [int]$BlobPort = 10000,
    [int]$WaitSeconds = 8
)

$ErrorActionPreference = "SilentlyContinue"

if ($env:CI -eq "true" -or $env:SKIP_AZURITE -eq "true") {
    exit 0
}

function Test-PortOpen([int]$Port) {
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $iar = $client.BeginConnect("127.0.0.1", $Port, $null, $null)
        $connected = $iar.AsyncWaitHandle.WaitOne(250, $false)
        if ($connected) { $client.EndConnect($iar) }
        $client.Close()
        return $connected
    }
    catch {
        return $false
    }
}

if (Test-PortOpen -Port $BlobPort) {
    Write-Host "[Dev] Azurite is already running on port $BlobPort."
    exit 0
}

$azuriteCmd = Get-Command azurite -ErrorAction SilentlyContinue
if (-not $azuriteCmd) {
    Write-Warning "[Dev] 'azurite' CLI not found on PATH. Install with: npm install -g azurite"
    exit 0
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$azuriteDir = Join-Path $repoRoot ".azurite"
New-Item -ItemType Directory -Force -Path $azuriteDir | Out-Null

Write-Host "[Dev] Starting Azurite in background ($azuriteDir)..."
$exe = if ($azuriteCmd.Source.EndsWith(".ps1")) { "pwsh" } else { $azuriteCmd.Source }
$argsList = if ($azuriteCmd.Source.EndsWith(".ps1")) {
    @("-NoProfile", "-WindowStyle", "Hidden", "-File", $azuriteCmd.Source, "--silent", "--location", $azuriteDir)
} else {
    @("--silent", "--location", $azuriteDir)
}

Start-Process -FilePath $exe -ArgumentList $argsList -WindowStyle Hidden | Out-Null

$deadline = (Get-Date).AddSeconds($WaitSeconds)
while ((Get-Date) -lt $deadline) {
    if (Test-PortOpen -Port $BlobPort) {
        Write-Host "[Dev] Azurite ready on port $BlobPort."
        exit 0
    }
    Start-Sleep -Milliseconds 250
}

Write-Warning "[Dev] Azurite started but port $BlobPort did not respond within ${WaitSeconds}s."
exit 0
