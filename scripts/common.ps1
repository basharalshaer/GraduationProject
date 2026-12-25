# Shared by the demo scripts. English only: Windows PowerShell 5 breaks Arabic text in script files.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'     # the progress bar makes zipping many times slower
$Root    = Split-Path $PSScriptRoot -Parent
$ApiDir  = Join-Path $Root 'Tafaqqad.Api'
$DataDir = Join-Path $Root 'demo-data'
$DemoZip = Join-Path $DataDir 'tafaqqad-demo.zip'
$ApiPort = 7281
$WebPort = 5173

function Write-Step([string]$Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

function Test-Port([int]$Port) {
    # This constructor tries IPv4 and IPv6 (Vite listens only on IPv6); Connect() on an empty client tries only IPv4
    try {
        (New-Object System.Net.Sockets.TcpClient -ArgumentList 'localhost', $Port).Close()
        return $true
    }
    catch { return $false }
}

function Wait-Port([int]$Port, [int]$Seconds) {
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) {
        if (Test-Port $Port) { return $true }
        Start-Sleep -Seconds 1
    }
    return $false
}

# The same connection string the API uses: User Secrets first, then appsettings.json
function Get-DbConnection {
    $value = $null
    $project = [xml](Get-Content (Join-Path $ApiDir 'Tafaqqad.Api.csproj') -Raw)
    $id = $project.Project.PropertyGroup.UserSecretsId | Where-Object { $_ } | Select-Object -First 1
    $files = @((Join-Path $env:APPDATA "Microsoft\UserSecrets\$id\secrets.json"), (Join-Path $ApiDir 'appsettings.json'))
    foreach ($file in $files) {
        if (-not (Test-Path $file)) { continue }
        $json = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($json.'ConnectionStrings:Default') { $value = $json.'ConnectionStrings:Default' }
        elseif ($json.ConnectionStrings.Default) { $value = $json.ConnectionStrings.Default }
        if ($value) { break }
    }
    if (-not $value) { throw 'No connection string was found.' }
    return New-Object System.Data.SqlClient.SqlConnectionStringBuilder $value
}

# Runs SQL on the master database. With -Query it returns the rows.
function Invoke-Sql($Connection, [string]$Sql, [switch]$Query) {
    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder $Connection.psbase.ConnectionString
    $builder['Initial Catalog'] = 'master'
    $builder['Connect Timeout'] = 60
    $sqlConnection = New-Object System.Data.SqlClient.SqlConnection $builder.psbase.ConnectionString
    try {
        $sqlConnection.Open()
        $command = $sqlConnection.CreateCommand()
        $command.CommandText = $Sql
        $command.CommandTimeout = 0
        if (-not $Query) { [void]$command.ExecuteNonQuery(); return }
        $table = New-Object System.Data.DataTable
        $table.Load($command.ExecuteReader())
        return $table.Rows
    }
    finally { $sqlConnection.Dispose() }
}

# SQL Server itself reads and writes the .bak file, and it can't always open your Desktop: use the Public folder
function New-WorkFolder {
    $path = Join-Path $env:PUBLIC ('tafaqqad-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $path | Out-Null
    return $path
}

# One zip with the database and the uploaded files (seals, photos, reports)
function Export-Demo([string]$ZipPath) {
    $connection = Get-DbConnection
    $name = $connection['Initial Catalog']
    $work = New-WorkFolder
    try {
        $bak = Join-Path $work 'database.bak'
        Invoke-Sql $connection "BACKUP DATABASE [$name] TO DISK = N'$bak' WITH INIT, FORMAT, COPY_ONLY"

        $uploads = Join-Path $ApiDir 'Uploads'
        if (Test-Path $uploads) { Copy-Item $uploads (Join-Path $work 'Uploads') -Recurse }

        New-Item -ItemType Directory -Path (Split-Path $ZipPath -Parent) -Force | Out-Null
        Compress-Archive -Path (Join-Path $work '*') -DestinationPath $ZipPath -Force
    }
    finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}
