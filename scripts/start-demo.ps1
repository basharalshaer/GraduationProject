# Starts the API and the website, and opens the browser. Works with no internet.
param([string]$Frontend)
. (Join-Path $PSScriptRoot 'common.ps1')

function Find-Frontend {
    $saved = Join-Path $PSScriptRoot 'frontend-path.txt'
    $parent = Split-Path $Root -Parent
    $places = @()
    if ($Frontend) { $places += $Frontend }
    if (Test-Path $saved) { $places += (Get-Content $saved -Raw -Encoding UTF8).Trim() }
    $places += Join-Path $parent 'tafaqqaq-app'
    $places += Get-ChildItem $parent -Directory | ForEach-Object { Join-Path $_.FullName 'tafaqqaq-app' }

    $found = $places | Where-Object { $_ -and (Test-Path (Join-Path $_ 'package.json')) } | Select-Object -First 1
    while (-not $found) {
        $answer = (Read-Host 'Where is the frontend folder (tafaqqaq-app)? Paste its full path').Trim().Trim('"')
        if ($answer -and (Test-Path (Join-Path $answer 'package.json'))) { $found = $answer }
        else { Write-Host 'There is no package.json in that folder.' -ForegroundColor Yellow }
    }
    Set-Content $saved $found -Encoding UTF8
    return $found
}

foreach ($tool in 'dotnet', 'npm') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not installed. See the README." }
}
$web = Find-Frontend

# ---- API ----
if (Test-Port $ApiPort) {
    Write-Step 'The API is already running.'
}
else {
    dotnet dev-certs https --check --trust | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Step 'Trusting the local https certificate (press Yes)'
        dotnet dev-certs https --trust
    }

    Write-Step 'Building the API'
    Push-Location $ApiDir
    try {
        dotnet build --nologo -v quiet
        if ($LASTEXITCODE -ne 0) {
            # With no internet the restore can fail although every package is already on this machine
            dotnet build --nologo -v quiet --no-restore
            if ($LASTEXITCODE -ne 0) { throw 'The API did not build. The errors are above.' }
        }
    }
    finally { Pop-Location }

    # The database is created or updated on start. Booking expiry is off, so the prepared bookings stay as they are.
    Write-Step 'Starting the API'
    Start-Process cmd -WorkingDirectory $ApiDir -ArgumentList '/k', 'title Tafaqqad API && dotnet run --no-build --launch-profile https -- --Database:MigrateOnStart=true --BookingExpiry:Enabled=false'
}

# ---- Website ----
if (Test-Port $WebPort) {
    Write-Step 'The website is already running.'
}
else {
    $envFile = Join-Path $web '.env'
    if (-not (Test-Path $envFile)) { Set-Content $envFile "VITE_API_URL=https://localhost:$ApiPort/api" -Encoding ASCII }
    if (-not (Test-Path (Join-Path $web 'node_modules'))) {
        Write-Step 'Installing the website packages (only the first time, needs internet)'
        Push-Location $web
        try {
            npm install
            if ($LASTEXITCODE -ne 0) { throw 'npm install failed.' }
        }
        finally { Pop-Location }
    }
    Write-Step 'Starting the website'
    Start-Process cmd -WorkingDirectory $web -ArgumentList '/k', "title Tafaqqad Website && npm run dev -- --port $WebPort --strictPort"
}

Write-Step 'Waiting for both of them'
if (-not (Wait-Port $ApiPort 120)) { throw 'The API did not start. Look at the "Tafaqqad API" window.' }
if (-not (Wait-Port $WebPort 60)) { throw 'The website did not start. Look at the "Tafaqqad Website" window.' }

Start-Process "http://localhost:$WebPort"
Write-Host 'Ready. Emails and codes appear in the "Tafaqqad API" window. Close both windows to stop.' -ForegroundColor Green
