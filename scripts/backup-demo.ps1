# Saves this machine's database and uploaded files into one zip, to share with the team.
. (Join-Path $PSScriptRoot 'common.ps1')

Write-Step 'Saving the database and the uploaded files'
Export-Demo $DemoZip
Write-Host "Saved: $DemoZip" -ForegroundColor Green
Write-Host 'Send this file to the team (USB or Drive, never Git). They put it in their demo-data folder and run restore-demo.cmd.'
