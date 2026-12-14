<#
.SYNOPSIS
    Runs the client conformance scenario: starts a SQL Data API server against a test database,
    creates the scenario table and runs the integration suite of every client against it.

.DESCRIPTION
    Works in Windows PowerShell 5.1 and in PowerShell 7 on any platform. Everything it creates is
    temporary: three API keys generated for this run, one table (sda_conformance) and a published
    copy of the server in the temp folder. The table is dropped at the end.

    Each client must have its dependencies installed first:
      clients/javascript   npm ci
      clients/python       pip install -e ".[dev]"
      clients/dotnet       (restored by dotnet test)

.EXAMPLE
    ./contracts/conformance/run.ps1 -Database sqlserver `
        -ConnectionString 'Server=(localdb)\MSSQLLocalDB;Database=tempdb;Integrated Security=True'

.EXAMPLE
    ./contracts/conformance/run.ps1 -Database postgres -Clients javascript,python
#>
param(
    [ValidateSet('sqlserver', 'postgres')]
    [string]$Database = 'sqlserver',

    # Defaults to SQLDATAAPI_TEST_SQLSERVER / SQLDATAAPI_TEST_POSTGRES, the variables the server tests use.
    [string]$ConnectionString,

    # javascript, python, dotnet; several as a list or as one comma-separated value
    [string[]]$Clients = @('javascript', 'python', 'dotnet'),

    [int]$Port = 5199
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

$Clients = @($Clients | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
foreach ($client in $Clients) {
    if (@('javascript', 'python', 'dotnet') -notcontains $client) { throw "Unknown client '$client'. Use javascript, python or dotnet." }
}

if (-not $ConnectionString) {
    if ($Database -eq 'sqlserver') { $ConnectionString = $env:SQLDATAAPI_TEST_SQLSERVER } else { $ConnectionString = $env:SQLDATAAPI_TEST_POSTGRES }
}
if (-not $ConnectionString) {
    throw "No connection string. Pass -ConnectionString or set SQLDATAAPI_TEST_SQLSERVER / SQLDATAAPI_TEST_POSTGRES."
}

function New-ApiKey {
    $bytes = New-Object byte[] 32
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $generator.GetBytes($bytes)
    $generator.Dispose()
    return 'sda_' + ([Convert]::ToBase64String($bytes) -replace '[+/=]', '')
}

# POSTs JSON with the admin key; a refusal is reported with the server's explanation.
function Invoke-Api([string]$path, $body) {
    try {
        return Invoke-RestMethod "$url/api/v1/connections/$connection/$path" -Method Post -Headers $adminHeaders `
            -ContentType 'application/json; charset=utf-8' -Body ([System.Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json)))
    }
    catch {
        $detail = $_.ErrorDetails.Message
        if (-not $detail -and $_.Exception.Response -and $_.Exception.Response.GetResponseStream) {
            $reader = New-Object System.IO.StreamReader($_.Exception.Response.GetResponseStream())
            $detail = $reader.ReadToEnd()
        }
        throw "POST $path failed: $($_.Exception.Message) $detail"
    }
}

function Invoke-Suite([string]$name, [string]$directory, [scriptblock]$command) {
    Write-Host ""
    Write-Host "== $name ==" -ForegroundColor Cyan
    Push-Location (Join-Path $root $directory)
    try {
        & $command | Out-Host
        return ($LASTEXITCODE -eq 0)
    }
    finally {
        Pop-Location
    }
}

$connection = 'conformance'
if ($Database -eq 'sqlserver') {
    $type = 'SqlServer'; $table = 'dbo.sda_conformance'; $dropSql = "if object_id('dbo.sda_conformance', 'U') is not null drop table dbo.sda_conformance"
}
else {
    $type = 'PostgreSql'; $table = 'public.sda_conformance'; $dropSql = 'drop table if exists public.sda_conformance'
}

$keys = @{ read = New-ApiKey; write = New-ApiKey; admin = New-ApiKey }
$url = "http://127.0.0.1:$Port"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("sda-conformance-" + [Guid]::NewGuid().ToString('N'))

# The server reads its configuration from these; the client suites read the SQLDATAAPI_* ones.
$settings = [ordered]@{
    'ASPNETCORE_URLS'                                      = $url
    'ASPNETCORE_ENVIRONMENT'                               = 'Production'
    "SqlDataApi__Connections__${connection}__Type"             = $type
    "SqlDataApi__Connections__${connection}__ConnectionString" = $ConnectionString
    'SqlDataApi__ApiKeys__0__Name'                         = 'conformance-read'
    'SqlDataApi__ApiKeys__0__Key'                          = $keys.read
    'SqlDataApi__ApiKeys__0__DefaultAccess'                = 'Read'
    'SqlDataApi__ApiKeys__1__Name'                         = 'conformance-write'
    'SqlDataApi__ApiKeys__1__Key'                          = $keys.write
    'SqlDataApi__ApiKeys__1__DefaultAccess'                = 'Write'
    'SqlDataApi__ApiKeys__2__Name'                         = 'conformance-admin'
    'SqlDataApi__ApiKeys__2__Key'                          = $keys.admin
    'SqlDataApi__ApiKeys__2__DefaultAccess'                = 'Admin'
    'SQLDATAAPI_URL'                                       = $url
    'SQLDATAAPI_CONNECTION'                                = $connection
    'SQLDATAAPI_TABLE'                                     = $table
    'SQLDATAAPI_KEY_READ'                                  = $keys.read
    'SQLDATAAPI_KEY_WRITE'                                 = $keys.write
    'SQLDATAAPI_KEY_ADMIN'                                 = $keys.admin
}
$previous = @{}
$server = $null
$failed = @()
$adminHeaders = @{ Authorization = "Bearer $($keys.admin)" }

try {
    Write-Host "Publishing the server..." -ForegroundColor Cyan
    dotnet publish (Join-Path $root 'src/server/FalconSoft.SqlDataApi.Server') -c Release -o (Join-Path $work 'server') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The server did not build.' }

    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }

    $server = Start-Process dotnet -ArgumentList ('"' + (Join-Path $work 'server/sql-data-api.dll') + '"') `
        -WorkingDirectory (Join-Path $work 'server') -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $work 'server.out.log') -RedirectStandardError (Join-Path $work 'server.err.log')

    $ready = $false
    foreach ($attempt in 1..60) {
        if ($server.HasExited) { break }
        try {
            Invoke-RestMethod "$url/health" -TimeoutSec 2 | Out-Null
            $ready = $true
            break
        }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) {
        Get-Content (Join-Path $work 'server.out.log'), (Join-Path $work 'server.err.log') -ErrorAction SilentlyContinue | Write-Host
        throw "The server did not start on $url."
    }
    Write-Host "Server is up on $url ($type)." -ForegroundColor Cyan

    # ReadAllText, not Get-Content: Windows PowerShell serialises Get-Content's string as an object.
    $script = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot "$Database.sql"))
    $created = Invoke-Api 'execute-script' @{ sql = $script }
    $badBatches = @($created.batches | Where-Object { $_.status -ne 'succeeded' })
    if ($badBatches.Count -gt 0) {
        throw "Could not create ${table}: $($badBatches | ConvertTo-Json -Depth 6)"
    }

    if ($Clients -contains 'javascript') {
        if (-not (Invoke-Suite 'JavaScript client' 'clients/javascript' { npm run test:integration --silent })) { $failed += 'javascript' }
    }
    if ($Clients -contains 'python') {
        if (-not (Invoke-Suite 'Python client' 'clients/python' { python -m pytest tests/integration -q })) { $failed += 'python' }
    }
    if ($Clients -contains 'dotnet') {
        if (-not (Invoke-Suite '.NET client' 'clients/dotnet' { dotnet test tests/FalconSoft.SqlDataApi.Client.Conformance --nologo -v q })) { $failed += 'dotnet' }
    }
}
finally {
    if ($server -and -not $server.HasExited) {
        try {
            Invoke-Api 'execute' @{ sql = $dropSql; commandType = 'Text' } | Out-Null
        }
        catch { Write-Warning "Could not drop ${table}: $_" }

        Stop-Process -Id $server.Id -Force
        $server.WaitForExit()
    }
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
if ($failed.Count -gt 0) {
    Write-Host "Conformance FAILED for: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "Conformance passed for: $($Clients -join ', ')" -ForegroundColor Green
