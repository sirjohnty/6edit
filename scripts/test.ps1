param([ValidateSet('Debug','Release')][string]$Configuration = 'Release')
. (Join-Path $PSScriptRoot 'common.ps1')
Assert-Sdk
Restore-Solution
Invoke-Dotnet tests @('run', '--project', $testProject, '-c', $Configuration, '--no-restore', '--', '--results-directory', $logDir, '--report-trx', '--minimum-expected-tests', '1')
