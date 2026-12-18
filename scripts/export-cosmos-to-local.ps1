param(
    [string]$DatabaseId = "UnBigBrotherDatabase",
    [string]$ContainerId = "UnBigBrotherContainer",
    [string]$OutputPath = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $repoRoot "src\UnTaskAlert\.local-db\subscribers.json"
}

# Read connection string from local.settings.json without echoing secrets
$settingsPath = Join-Path $repoRoot "src\UnTaskAlert\local.settings.json"
$endpoint = "https://localhost:8081/"
$accountKey = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw=="

if (Test-Path $settingsPath) {
    $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $connStr = $settings.Values.CosmosDbConnectionString
    if (-not [string]::IsNullOrWhiteSpace($connStr)) {
        if ($connStr -match "AccountEndpoint=([^;]+)") { $endpoint = $Matches[1].TrimEnd('/') + "/" }
        if ($connStr -match "AccountKey=([^;]+)") { $accountKey = $Matches[1] }
    }
}

$uri = [Uri]$endpoint
if ($uri.Host -notin @("localhost", "127.0.0.1")) {
    Write-Warning "CosmosDbConnectionString points to '$($uri.Host)' (not localhost). Proceeding to read documents from configured endpoint."
}

# Build Cosmos DB REST API HMAC-SHA256 authorization header
$utcDate = [DateTime]::UtcNow.ToString("r")
$verb = "get"
$resourceType = "docs"
$resourceLink = "dbs/$DatabaseId/colls/$ContainerId"
$payload = "$verb`n$resourceType`n$resourceLink`n$($utcDate.ToLowerInvariant())`n`n"

$hmac = New-Object System.Security.Cryptography.HMACSHA256
$hmac.Key = [Convert]::FromBase64String($accountKey)
$hash = $hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($payload))
$sig = [Convert]::ToBase64String($hash)
$authHeader = [Uri]::EscapeDataString("type=master&ver=1.0&sig=$sig")

$headers = @{
    "authorization" = $authHeader
    "x-ms-date" = $utcDate
    "x-ms-version" = "2018-12-31"
    "x-ms-max-item-count" = "1000"
}

$docsUrl = "${endpoint}dbs/$DatabaseId/colls/$ContainerId/docs"
Write-Host "[Export] Querying $DatabaseId/$ContainerId at $($uri.Host):$($uri.Port)..."

$response = Invoke-RestMethod -Uri $docsUrl -Headers $headers -Method Get -SkipCertificateCheck
$docs = @($response.Documents)

# Strip Cosmos system properties (_rid, _self, _etag, _attachments, _ts)
$cleaned = foreach ($doc in $docs) {
    $obj = [ordered]@{}
    foreach ($prop in $doc.PSObject.Properties) {
        if (-not $prop.Name.StartsWith("_")) {
            $obj[$prop.Name] = $prop.Value
        }
    }
    [PSCustomObject]$obj
}

$outDir = Split-Path -Parent $OutputPath
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$json = ConvertTo-Json -InputObject @($cleaned) -Depth 10
[System.IO.File]::WriteAllText($OutputPath, $json, [System.Text.UTF8Encoding]::new($false))

Write-Host "[Export] Exported $($cleaned.Count) subscriber(s) to $OutputPath"
