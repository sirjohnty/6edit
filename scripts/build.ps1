param([ValidateSet('Debug','Release')][string]$Configuration = 'Release', [switch]$UpdateLocks)
. (Join-Path $PSScriptRoot 'common.ps1')
Assert-Sdk
Restore-Solution $UpdateLocks.IsPresent
Invoke-Dotnet build @('build', $solution, '-c', $Configuration, '--no-restore', "-bl:$logDir/build.binlog")
