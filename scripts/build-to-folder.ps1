$ErrorActionPreference = 'Stop'
$destination = 'C:\Users\mjohn\Desktop\GTA6\6edit-1.0'
$storeLock = $null
$archive = $null
$legacy = $null
$installed = $false
$rootInstalled = $false
$changes = [Collections.Generic.List[object]]::new()

function Assert-OrdinaryPath([string]$path) {
    for ($entry = [IO.Path]::GetFullPath($path); $entry; $entry = Split-Path -Parent $entry) {
        if ((Test-Path -LiteralPath $entry) -and
            (Get-Item -Force -LiteralPath $entry).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Linked output path found at $entry"
        }
    }
}

function Archive-File([string]$path, [string]$relative) {
    $backup = Join-Path $archive $relative
    Assert-OrdinaryPath $path
    [IO.Directory]::CreateDirectory((Split-Path -Parent $backup)) | Out-Null
    [IO.File]::Move($path, $backup)
    $changes.Add([pscustomobject]@{Source=$path; Backup=$backup; Directory=$false})
}

try {
    Assert-OrdinaryPath $destination
    $executable = Join-Path $destination '6edit.exe'
    $application = Join-Path $destination 'Data\Application'
    $running = Get-Process -Name '6edit' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -in @($executable, (Join-Path $application '6edit.exe')) }
    if ($running) { throw 'Close 6edit before building.' }
    [IO.Directory]::CreateDirectory((Join-Path $destination 'Data')) | Out-Null
    Assert-OrdinaryPath (Join-Path $destination 'Data\store.lock')
    $storeLock = [IO.File]::Open((Join-Path $destination 'Data\store.lock'),
        [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)

    $published = & (Join-Path $PSScriptRoot 'publish-portable.ps1')
    $payload = Split-Path -Parent $published
    $manifestPath = Join-Path (Split-Path -Parent $payload) 'manifest.json'
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    foreach ($entry in $manifest.payload) {
        $target = [IO.Path]::GetFullPath((Join-Path $destination $entry.path))
        if (!$target.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase) -or
            ($entry.path -notin @('6edit.exe','6edit.ini') -and
             $entry.path -notmatch '^(?i:Data[\\/]Application[\\/])')) {
            throw 'Unexpected release output path.'
        }
        Assert-OrdinaryPath $target
        if ((Get-FileHash -LiteralPath (Join-Path $payload $entry.path)).Hash -ne $entry.sha256) {
            throw "Build file failed verification. $($entry.path)"
        }
    }

    $artifacts = & (Join-Path $PSScriptRoot 'get-artifacts-path.ps1')
    $archive = Join-Path $artifacts ('deployment-backups/' + [guid]::NewGuid().ToString('N'))
    Assert-OrdinaryPath $archive
    [IO.Directory]::CreateDirectory($archive) | Out-Null
    $prepared = Join-Path $archive 'new-application'
    Copy-Item -LiteralPath (Join-Path $payload 'Data\Application') -Destination $prepared -Recurse
    foreach ($entry in $manifest.payload | Where-Object path -match '^(?i:Data[\\/]Application[\\/])') {
        $relative = $entry.path.Substring('Data/Application/'.Length)
        if ((Get-FileHash -LiteralPath (Join-Path $prepared $relative)).Hash -ne $entry.sha256) {
            throw 'Prepared application copy failed verification.'
        }
    }

    # Recognise a previous flat distribution before relocating its application files.
    $legacyAssembly = Join-Path $destination 'SixEdit.Desktop.dll'
    if (Test-Path -LiteralPath $legacyAssembly) {
        $legacyHash = (Get-FileHash -LiteralPath $legacyAssembly).Hash
        foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $artifacts 'portable') -Directory) {
            $path = Join-Path $folder.FullName 'manifest.json'
            if (!(Test-Path -LiteralPath $path)) { continue }
            $candidate = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
            if ($candidate.payload | Where-Object { $_.path -eq 'SixEdit.Desktop.dll' -and $_.sha256 -eq $legacyHash }) {
                $legacy = $candidate
                break
            }
        }
        if (!$legacy) { throw 'The existing flat application could not be identified. Its files were retained.' }
        foreach ($entry in $legacy.payload) {
            if ($entry.path -in @('6edit.exe','6edit.ini')) { continue }
            $old = [IO.Path]::GetFullPath((Join-Path $destination $entry.path))
            if (!$old.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase) -or
                $entry.path -match '^(?i:Data)([\\/]|$)') { throw 'Unexpected legacy payload path.' }
            if (Test-Path -LiteralPath $old -PathType Leaf) { Archive-File $old ('legacy/' + $entry.path) }
        }
    }
    Assert-OrdinaryPath $application
    if (Test-Path -LiteralPath $application) {
        $backup = Join-Path $archive 'previous-application'
        [IO.Directory]::Move($application, $backup)
        $changes.Add([pscustomobject]@{Source=$application; Backup=$backup; Directory=$true})
    }
    [IO.Directory]::Move($prepared, $application)
    $installed = $true
    if (Test-Path -LiteralPath $executable) { Archive-File $executable '6edit.exe' }
    [IO.File]::Copy($published, $executable)
    $rootInstalled = $true
    $ini = Join-Path $destination '6edit.ini'
    if (!(Test-Path -LiteralPath $ini) -and !(Test-Path -LiteralPath (Join-Path $destination 'Data\settings.json'))) {
        [IO.File]::Copy((Join-Path $payload '6edit.ini'), $ini)
    }
    Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $application 'release-manifest.json') -Force
    if ($legacy) {
        $directories = foreach ($entry in $legacy.payload) {
            $parent = Split-Path -Parent (Join-Path $destination $entry.path)
            while ($parent -and $parent -ne $destination) {
                $parent
                $parent = Split-Path -Parent $parent
            }
        }
        foreach ($directory in $directories | Sort-Object -Unique | Sort-Object { $_.Length } -Descending) {
            if (!$directory.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Unexpected legacy directory.'
            }
            Assert-OrdinaryPath $directory
            if ((Test-Path -LiteralPath $directory -PathType Container) -and
                !(Get-ChildItem -Force -LiteralPath $directory | Select-Object -First 1)) {
                [IO.Directory]::Delete($directory)
            }
        }
    }
    Write-Host ""
    Write-Host "Build ready at $executable"
    Write-Host "Shared runtime requirements are in Data\Application\Runtime-requirements.txt"
    Write-Host "Previous application files are retained in $archive"
}
catch {
    Write-Host ("Build failed. " + $_.Exception.Message) -ForegroundColor Red
    try {
        if ($rootInstalled) { [IO.File]::Move($executable, (Join-Path $archive 'failed-launcher.exe')) }
        if ($installed) { [IO.Directory]::Move($application, (Join-Path $archive 'failed-application')) }
        for ($i = $changes.Count - 1; $i -ge 0; $i--) {
            $change = $changes[$i]
            if ($change.Directory) { [IO.Directory]::Move($change.Backup, $change.Source) }
            else {
                [IO.Directory]::CreateDirectory((Split-Path -Parent $change.Source)) | Out-Null
                [IO.File]::Move($change.Backup, $change.Source)
            }
        }
    }
    catch { Write-Host ("Automatic rollback could not finish. " + $_.Exception.Message) -ForegroundColor Red }
    if ($archive) { Write-Host "Application evidence is retained in $archive" }
    exit 1
}
finally {
    if ($storeLock) { $storeLock.Dispose() }
}
