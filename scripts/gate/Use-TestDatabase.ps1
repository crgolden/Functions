[string[]]$Command = @($args)
$script:noCommandMessage = 'Use-TestDatabase.ps1 was given no command to run'
$script:localSettingsFile = 'Functions/local.settings.json'
$script:noSettingsMessage = "CuratorTestDatabaseConnection is not in the environment and $script:localSettingsFile does not exist"
$script:missingSettingMessage = "CuratorTestDatabaseConnection is missing from the environment and from $script:localSettingsFile"
if (-not $Command.Count) {
    Write-Host $script:noCommandMessage
    exit 1
}
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($env:CuratorTestDatabaseConnection)) {
    $localSettingsPath = Join-Path $repo $script:localSettingsFile
    if (-not (Test-Path -LiteralPath $localSettingsPath)) {
        Write-Host $script:noSettingsMessage
        exit 1
    }
    $env:CuratorTestDatabaseConnection = (Get-Content -LiteralPath $localSettingsPath -Raw | ConvertFrom-Json).Values.CuratorTestDatabaseConnection
    if ([string]::IsNullOrWhiteSpace($env:CuratorTestDatabaseConnection)) {
        Write-Host $script:missingSettingMessage
        exit 1
    }
}
Set-Location -LiteralPath $repo
$global:LASTEXITCODE = $null
& $Command[0] @($Command | Select-Object -Skip 1)
if ($null -eq $global:LASTEXITCODE) { exit 1 }
exit $global:LASTEXITCODE
