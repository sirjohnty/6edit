param([string]$Destination, [switch]$Check)
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path -Parent $PSScriptRoot
$artifactsPath = & (Join-Path $PSScriptRoot 'get-artifacts-path.ps1')
if ([string]::IsNullOrWhiteSpace($Destination)) {
    $localOutput = Join-Path $sourceRoot '.release-root'
    if (Test-Path -LiteralPath $localOutput -PathType Leaf) {
        $Destination = (Get-Content -Raw -LiteralPath $localOutput -ErrorAction Stop).Trim()
        if ([string]::IsNullOrWhiteSpace($Destination)) { throw 'The .release-root path is empty.' }
    } else {
        $project = [xml](Get-Content -Raw -LiteralPath (Join-Path $sourceRoot 'Directory.Build.props'))
        $Destination = Join-Path $artifactsPath ('release/6edit-' + $project.Project.PropertyGroup.Version)
    }
}
$destination = [IO.Path]::GetFullPath([IO.Path]::Combine($sourceRoot, $Destination))
if ($destination.Equals($sourceRoot, [StringComparison]::OrdinalIgnoreCase) -or
    $sourceRoot.StartsWith($destination.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
    ($destination.StartsWith($sourceRoot + '\', [StringComparison]::OrdinalIgnoreCase) -and
     !$destination.StartsWith($artifactsPath.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase))) {
    throw 'Choose a release destination outside the source tree or inside its configured artifacts folder.'
}
if ($Check) { Write-Output $destination; return }
$locks = [Collections.Generic.List[IO.FileStream]]::new()
$changes = [Collections.Generic.List[object]]::new()
$newFiles = [Collections.Generic.List[string]]::new()
$removedDirectories = [Collections.Generic.List[string]]::new()
$archive = $null
$legacy = $null

function Assert-OrdinaryPath([string]$path) {
    for ($entry = [IO.Path]::GetFullPath($path); $entry; $entry = Split-Path -Parent $entry) {
        if ((Test-Path -LiteralPath $entry) -and
            (Get-Item -Force -LiteralPath $entry).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Linked output path found at $entry"
        }
    }
}

function Move-Tracked([string]$source, [string]$target) {
    $source = [IO.Path]::GetFullPath($source)
    $target = [IO.Path]::GetFullPath($target)
    $renamingData = $source.Equals($previousData, [StringComparison]::OrdinalIgnoreCase) -and
        $target.Equals($data, [StringComparison]::OrdinalIgnoreCase)
    if (!$source.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase) -or
        (!$renamingData -and
         !($archive -and $target.StartsWith($archive + '\', [StringComparison]::OrdinalIgnoreCase)) -and
         !$target.StartsWith($store + '\', [StringComparison]::OrdinalIgnoreCase))) {
        throw 'Unexpected migration path.'
    }
    Assert-OrdinaryPath $source
    Assert-OrdinaryPath $target
    if (Test-Path -LiteralPath $target) { throw "The migration destination is occupied. $target" }
    [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    $directory = Test-Path -LiteralPath $source -PathType Container
    if ($directory) { [IO.Directory]::Move($source, $target) }
    else { [IO.File]::Move($source, $target) }
    $changes.Add([pscustomobject]@{Source=$source; Target=$target; Directory=$directory})
}

function Remove-EmptyDirectory([string]$path) {
    $path = [IO.Path]::GetFullPath($path)
    if (!$path.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected empty-directory path.' }
    Assert-OrdinaryPath $path
    if ((Test-Path -LiteralPath $path -PathType Container) -and
        !(Get-ChildItem -Force -LiteralPath $path | Select-Object -First 1)) {
        [IO.Directory]::Delete($path)
        $removedDirectories.Add($path)
    }
}

try {
    Assert-OrdinaryPath $destination
    $executable = Join-Path $destination '6edit.exe'
    $data = Join-Path $destination '6edit-data'
    $previousData = Join-Path $destination 'Data'
    $store = Join-Path $data 'Store'
    $oldApplication = Join-Path $data 'Application'
    $running = Get-Process -Name '6edit' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -in @($executable, (Join-Path $data '6edit.exe'), (Join-Path $oldApplication '6edit.exe'),
            (Join-Path $previousData '6edit.exe'), (Join-Path $previousData 'Application\6edit.exe')) }
    if ($running) { throw 'Close 6edit before building.' }
    if (Test-Path -LiteralPath $previousData) {
        if (Test-Path -LiteralPath $data) {
            Remove-EmptyDirectory $previousData
            if (Test-Path -LiteralPath $previousData) { throw 'Both support folders are populated. Their files were retained.' }
        } else {
            # Prevent a new launch through the normal entry point while old
            # store handles are closed for the directory rename.
            if (Test-Path -LiteralPath $executable) {
                Assert-OrdinaryPath $executable
                $locks.Add([IO.File]::Open($executable, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Delete))
            }
            $owners = [Collections.Generic.List[IO.FileStream]]::new()
            try {
                foreach ($relative in @('store.lock','Store\store.lock')) {
                    $path = Join-Path $previousData $relative
                    Assert-OrdinaryPath $path
                    if (Test-Path -LiteralPath $path) {
                        $owners.Add([IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None))
                    }
                }
            } finally { foreach ($handle in $owners) { $handle.Dispose() } }
            Move-Tracked $previousData $data
        }
    }
    [IO.Directory]::CreateDirectory($data) | Out-Null
    $legacyLock = Join-Path $data 'store.lock'
    Assert-OrdinaryPath $legacyLock
    $locks.Add([IO.File]::Open($legacyLock, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None))
    Assert-OrdinaryPath $store
    [IO.Directory]::CreateDirectory($store) | Out-Null
    $locks.Add([IO.File]::Open((Join-Path $store 'store.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None))

    $published = & (Join-Path $PSScriptRoot 'publish-portable.ps1')
    $payload = Split-Path -Parent $published
    $manifestPath = Join-Path (Split-Path -Parent $payload) 'manifest.json'
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    foreach ($entry in $manifest.payload) {
        $target = [IO.Path]::GetFullPath((Join-Path $destination $entry.path))
        if (!$target.StartsWith($destination + '\', [StringComparison]::OrdinalIgnoreCase) -or
            ($entry.path -notin @('6edit.exe','6edit.ini') -and
             $entry.path -notmatch '^(?i:6edit-data[\\/])') -or
            $entry.path -match '^(?i:6edit-data[\\/](Store|Application|originals|backups|operations|staging|cache|logs)([\\/]|$)|6edit-data[\\/](store|settings|catalogue|initial|prepared-store))') {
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
    $prepared = Join-Path $archive 'new-data'
    Copy-Item -LiteralPath (Join-Path $payload '6edit-data') -Destination $prepared -Recurse
    $programFiles = @($manifest.payload | Where-Object path -match '^(?i:6edit-data[\\/])')
    foreach ($entry in $programFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $prepared $entry.path.Substring('6edit-data/'.Length))).Hash -ne $entry.sha256) {
            throw 'Prepared program copy failed verification.'
        }
    }

    # Earlier flat releases are identified by their published assembly digest.
    $legacyAssembly = Join-Path $destination 'SixEdit.Desktop.dll'
    if (Test-Path -LiteralPath $legacyAssembly) {
        $hash = (Get-FileHash -LiteralPath $legacyAssembly).Hash
        foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $artifacts 'portable') -Directory) {
            $path = Join-Path $folder.FullName 'manifest.json'
            if (!(Test-Path -LiteralPath $path)) { continue }
            $candidate = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
            if ($candidate.payload | Where-Object { $_.path -eq 'SixEdit.Desktop.dll' -and $_.sha256 -eq $hash }) {
                $legacy = $candidate
                break
            }
        }
        if (!$legacy) { throw 'The existing flat application could not be identified. Its files were retained.' }
        foreach ($entry in $legacy.payload) {
            if ($entry.path -in @('6edit.exe','6edit.ini')) { continue }
            if ($entry.path -match '^(?i:Data)([\\/]|$)') { throw 'Unexpected legacy program path.' }
            $old = Join-Path $destination $entry.path
            if (Test-Path -LiteralPath $old -PathType Leaf) { Move-Tracked $old (Join-Path $archive ('legacy/' + $entry.path)) }
        }
    }

    # Store metadata is moved last so an interrupted migration retains its witness.
    $stateNames = @('store.json','settings.json','catalogue.sqlite','catalogue.sqlite-journal','catalogue.sqlite-wal','catalogue.sqlite-shm',
        'initialising.json','initialisation-complete.json','prepared-store.json','originals','backups','operations','staging','cache','logs')
    $state = @(Get-ChildItem -Force -LiteralPath $data | Where-Object {
        $_.Name -in $stateNames -or $_.Name -match '^settings[.-].*\.(json|ini)$' -or
        $_.Name -match '^initial-stage-[a-f0-9]{32}$'
    } | Sort-Object { $_.Name -eq 'store.json' })
    foreach ($entry in $state) {
        if ($entry.PSIsContainer -and !(Get-ChildItem -Force -LiteralPath $entry.FullName | Select-Object -First 1)) {
            Remove-EmptyDirectory $entry.FullName
        } else {
            Move-Tracked $entry.FullName (Join-Path $store $entry.Name)
        }
    }
    if (Test-Path -LiteralPath $oldApplication) { Move-Tracked $oldApplication (Join-Path $archive 'previous-application') }

    foreach ($entry in $programFiles) {
        $relative = $entry.path.Substring('6edit-data/'.Length)
        $target = Join-Path $data $relative
        if (Test-Path -LiteralPath $target) { Move-Tracked $target (Join-Path $archive ('previous-data/' + $relative)) }
        [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
        [IO.File]::Copy((Join-Path $prepared $relative), $target)
        $newFiles.Add($target)
    }
    if (Test-Path -LiteralPath $executable) { Move-Tracked $executable (Join-Path $archive '6edit.exe') }
    [IO.File]::Copy($published, $executable)
    $newFiles.Add($executable)
    $ini = Join-Path $destination '6edit.ini'
    if (!(Test-Path -LiteralPath $ini) -and !(Test-Path -LiteralPath (Join-Path $store 'settings.json'))) {
        [IO.File]::Copy((Join-Path $payload '6edit.ini'), $ini)
        $newFiles.Add($ini)
    }
    $installedManifest = Join-Path $data 'release-manifest.json'
    if (Test-Path -LiteralPath $installedManifest) { Move-Tracked $installedManifest (Join-Path $archive 'release-manifest.json') }
    [IO.File]::Copy($manifestPath, $installedManifest)
    $newFiles.Add($installedManifest)

    foreach ($name in @('originals','backups','operations','staging','cache','logs')) { Remove-EmptyDirectory (Join-Path $store $name) }
    foreach ($folder in Get-ChildItem -Directory -LiteralPath $store -Filter 'initial-stage-*') {
        if ($folder.Name -match '^initial-stage-[a-f0-9]{32}$') { Remove-EmptyDirectory $folder.FullName }
    }
    if ($legacy) {
        $directories = foreach ($entry in $legacy.payload) {
            $parent = Split-Path -Parent (Join-Path $destination $entry.path)
            while ($parent -and $parent -ne $destination) { $parent; $parent = Split-Path -Parent $parent }
        }
        foreach ($directory in $directories | Sort-Object -Unique | Sort-Object { $_.Length } -Descending) { Remove-EmptyDirectory $directory }
    }
    Write-Host ""
    Write-Host "Build ready at $executable"
    Write-Host "Program files are in 6edit-data. Persistent records are in 6edit-data\Store."
    Write-Host "Shared runtime requirements are in 6edit-data\Runtime-requirements.txt"
    Write-Host "Previous program files are retained in $archive"
}
catch {
    Write-Host ("Build failed. " + $_.Exception.Message) -ForegroundColor Red
    try {
        $i = 0
        foreach ($path in $newFiles) {
            $failed = Join-Path $archive ('failed/' + $i++)
            [IO.Directory]::CreateDirectory((Split-Path -Parent $failed)) | Out-Null
            [IO.File]::Move($path, $failed)
        }
        foreach ($directory in $removedDirectories) { [IO.Directory]::CreateDirectory($directory) | Out-Null }
        foreach ($handle in $locks) { $handle.Dispose() }
        for ($i = $changes.Count - 1; $i -ge 0; $i--) {
            $change = $changes[$i]
            [IO.Directory]::CreateDirectory((Split-Path -Parent $change.Source)) | Out-Null
            if ($change.Directory) { [IO.Directory]::Move($change.Target, $change.Source) }
            else { [IO.File]::Move($change.Target, $change.Source) }
        }
    }
    catch { Write-Host ("Automatic rollback could not finish. " + $_.Exception.Message) -ForegroundColor Red }
    if ($archive) { Write-Host "Migration evidence is retained in $archive" }
    exit 1
}
finally {
    foreach ($handle in $locks) { $handle.Dispose() }
    if ($archive -and !(Test-Path -LiteralPath (Join-Path $data 'store.json'))) {
        try {
            if ((Test-Path -LiteralPath $legacyLock) -and (Get-Item -LiteralPath $legacyLock).Length -eq 0) {
                [IO.File]::Delete($legacyLock)
            }
        }
        catch [IO.IOException] { }
        catch [UnauthorizedAccessException] { }
    }
}
