# D-113: starts the assistant's development site at http://localhost:5256 on its own database TOP4HoneyChainsAssistant (never on
# TOP4HoneyChainsDb; the demo on port 5255 is not touched). The database holds only the live test set (create-test-set), no real data.
# Fake SMS: no message leaves this machine. The settings exist only as environment variables of the started process.
#
#   -Rebuild  drops and builds the database again: db/install, every script of db/migrations, then create-test-set. The generated
#             passwords are written only to a new folder under %LOCALAPPDATA%\TOP4-assistant-dev (its path is printed, never a password).
#             Without -Rebuild the database is built only when it does not exist.
#   -Fake     uses the Fake model even when a key is in the user-secrets. Without it: OpenAICompatible when Assistant:ApiKey is in the
#             user-secrets of the web project (BaseUrl and Model from there too), otherwise Fake.
#   -Off      starts with Features:Assistant off (to check that the assistant leaves no trace).
#
# Stop with Ctrl+C.

param(
    [switch]$Rebuild,
    [switch]$Fake,
    [switch]$Off
)

$ErrorActionPreference = 'Stop'

$Database = 'TOP4HoneyChainsAssistant'
$Server = '(localdb)\MSSQLLocalDB'
$Port = 5256
$project = Join-Path $PSScriptRoot 'TOP4HONEYCHAINS\TOP4HoneyChains.Web'
if (-not (Test-Path $project)) { throw "Project not found: $project" }
$connection = "Server=$Server;Database=$Database;Trusted_Connection=True;TrustServerCertificate=True"

if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) { throw "Port $Port is already in use. Stop the running site first." }

function Invoke-Sql([string]$database, [string]$query) {
    & sqlcmd -S $Server -E -I -b -d $database -Q $query | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed: $query" }
}

function Invoke-SqlFile([string]$file) {
    & sqlcmd -S $Server -E -I -b -f 65001 -d $Database -i $file | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed: $file" }
}

$exists = (& sqlcmd -S $Server -E -I -h -1 -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE name = N'$Database'").Trim() -eq '1'
if ($Rebuild -or -not $exists) {
    if ($Database -ne 'TOP4HoneyChainsAssistant') { throw 'This script builds only TOP4HoneyChainsAssistant.' }
    Write-Host "Building the database $Database (install scripts, migrations, test set)..."
    Invoke-Sql 'master' "IF DB_ID(N'$Database') IS NOT NULL BEGIN ALTER DATABASE [$Database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$Database]; END; CREATE DATABASE [$Database];"
    foreach ($file in @('01_schema.sql', '02_reference_data.sql')) { Invoke-SqlFile (Join-Path $PSScriptRoot "db\install\$file") }
    Get-ChildItem (Join-Path $PSScriptRoot 'db\migrations') -Filter '*.sql' | Sort-Object Name | ForEach-Object { Invoke-SqlFile $_.FullName }

    # create-test-set as on the server, against this database only; the logins go to a new folder outside the repository
    $out = Join-Path $env:LOCALAPPDATA ('TOP4-assistant-dev\test-set-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $env:ConnectionStrings__DefaultConnection = $connection
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:App__PublicBaseUrl = "http://localhost:$Port"
    $env:Features__OrgRoleModel = 'true'; $env:Features__CustodyIntake = 'true'; $env:Features__BeekeeperAccounts = 'true'; $env:Features__ConsumerAccounts = 'true'
    $env:Sms__Provider = 'Fake'; $env:Sms__AllowFake = 'true'
    try {
        & dotnet run --no-launch-profile --project $project -- create-test-set --sets 2 --out $out | Where-Object { $_ -notmatch 'password' } | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "create-test-set failed ($LASTEXITCODE)." }
    } finally {
        foreach ($n in 'ConnectionStrings__DefaultConnection', 'ASPNETCORE_ENVIRONMENT', 'App__PublicBaseUrl', 'Features__OrgRoleModel', 'Features__CustodyIntake',
                       'Features__BeekeeperAccounts', 'Features__ConsumerAccounts', 'Sms__Provider', 'Sms__AllowFake') { Remove-Item "env:$n" -ErrorAction SilentlyContinue }
    }
    Write-Host "Test-set logins: $out"
}

# the provider: OpenAICompatible when the user-secrets hold a key (its value is never shown), otherwise Fake
$provider = 'Fake'
if (-not $Fake) {
    foreach ($line in (& dotnet user-secrets list --project $project 2>$null)) {
        if ($line -match '^Assistant:ApiKey = \S') { $provider = 'OpenAICompatible' }
    }
}

$settings = [ordered]@{
    'ASPNETCORE_ENVIRONMENT'               = 'Development'
    'ASPNETCORE_URLS'                      = "http://localhost:$Port"
    'ConnectionStrings__DefaultConnection' = $connection
    'App__PublicBaseUrl'                   = "http://localhost:$Port"
    'Sms__Provider'                        = 'Fake'
    'Sms__AllowFake'                       = 'true'
    'Features__OrgRoleModel'               = 'true'
    'Features__CustodyIntake'              = 'true'
    'Features__BeekeeperAccounts'          = 'true'
    'Features__ConsumerAccounts'           = 'true'
    'Features__Assistant'                  = $(if ($Off) { 'false' } else { 'true' })
    'Assistant__Provider'                  = $provider
    'Assistant__Audience'                  = 'TestOrganizations'
    'Assistant__AllowedDatabases'          = $Database
    # the development site only: role trials of ~80 turns a day per organization (about 6 000 input tokens a turn) would hit the
    # product default of 200 000 tokens per organization and day (appsettings.json, unchanged)
    'Assistant__DailyTokensPerOrg'         = '5000000'
}

$startInfo = New-Object System.Diagnostics.ProcessStartInfo
$startInfo.FileName = 'dotnet'
$startInfo.Arguments = "run --no-launch-profile --project `"$project`""
$startInfo.WorkingDirectory = $PSScriptRoot
$startInfo.UseShellExecute = $false
foreach ($name in $settings.Keys) { $startInfo.EnvironmentVariables[$name] = $settings[$name] }

$state = if ($Off) { 'off' } else { "on, $provider" }
Write-Host "TOP4HoneyChains assistant site: http://localhost:$Port  (database $Database, assistant $state; Ctrl+C to stop)"
$process = [System.Diagnostics.Process]::Start($startInfo)
try { $process.WaitForExit() } finally { if (-not $process.HasExited) { $process.Kill($true) } }
