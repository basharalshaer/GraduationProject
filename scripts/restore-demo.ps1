# Replaces this machine's database with the one in the demo zip.
param([string]$File)
. (Join-Path $PSScriptRoot 'common.ps1')

if (-not $File) { $File = $DemoZip }
if (-not (Test-Path $File)) { throw "Not found: $File" }
if (Test-Port $ApiPort) { throw 'Close the API first (the "Tafaqqad API" window or Visual Studio).' }

$connection = Get-DbConnection
$name = $connection['Initial Catalog']
Write-Host "This REPLACES the database '$name' on this machine." -ForegroundColor Yellow
if ((Read-Host 'Type yes to continue') -ne 'yes') { Write-Host 'Nothing was changed.'; exit 0 }

$files = @(Invoke-Sql $connection "SELECT type, physical_name FROM sys.master_files WHERE database_id = DB_ID(N'$name')" -Query)
$exists = $files.Count -gt 0
if ($exists) {
    $safety = Join-Path $DataDir ('before-restore-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.zip')
    Write-Step "Keeping a copy of the current data: $safety"
    Export-Demo $safety
}

$work = New-WorkFolder
try {
    Expand-Archive $File -DestinationPath $work
    $bak = Join-Path $work 'database.bak'
    if (-not (Test-Path $bak)) { throw 'This zip was not made by backup-demo.cmd.' }

    # The backup remembers the file paths of the other machine. Use the files this machine's database already has,
    # or the default folder of its SQL Server when there is no database yet.
    if ($exists) {
        $mdf = ($files | Where-Object { $_['type'] -eq 0 } | Select-Object -First 1)['physical_name']
        $ldf = ($files | Where-Object { $_['type'] -eq 1 } | Select-Object -First 1)['physical_name']
    }
    else {
        $folder = @(Invoke-Sql $connection "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400)) AS P" -Query)[0]['P']
        if (-not $folder -or $folder -is [DBNull]) { $folder = $env:USERPROFILE }
        $mdf = Join-Path $folder "$name.mdf"
        $ldf = Join-Path $folder "${name}_log.ldf"
    }
    $moves = foreach ($row in @(Invoke-Sql $connection "RESTORE FILELISTONLY FROM DISK = N'$bak'" -Query)) {
        $target = if ($row['Type'] -eq 'L') { $ldf } else { $mdf }
        "MOVE N'$($row['LogicalName'])' TO N'$target'"
    }

    Write-Step 'Restoring the database'
    if ($exists) { Invoke-Sql $connection "ALTER DATABASE [$name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE" }
    try {
        Invoke-Sql $connection ("RESTORE DATABASE [$name] FROM DISK = N'$bak' WITH REPLACE, " + ($moves -join ', '))
    }
    finally {
        Invoke-Sql $connection "IF DB_ID(N'$name') IS NOT NULL AND DATABASEPROPERTYEX(N'$name', 'Status') = 'ONLINE' ALTER DATABASE [$name] SET MULTI_USER"
    }

    $uploads = Join-Path $work 'Uploads'
    if (Test-Path $uploads) {
        Write-Step 'Copying the uploaded files'
        Copy-Item $uploads $ApiDir -Recurse -Force
    }
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host 'Done. Run start-demo.cmd.' -ForegroundColor Green
