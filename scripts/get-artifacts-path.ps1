$projectRoot = Split-Path -Parent $PSScriptRoot
$setting = Join-Path $projectRoot '.artifacts-root'
$directory = if (Test-Path -LiteralPath $setting -PathType Leaf) {
    (Get-Content -Raw -LiteralPath $setting -ErrorAction Stop).Trim()
} else { 'artifacts' }
if ([string]::IsNullOrWhiteSpace($directory)) { throw 'The .artifacts-root path is empty.' }
[IO.Path]::GetFullPath([IO.Path]::Combine($projectRoot, $directory))
