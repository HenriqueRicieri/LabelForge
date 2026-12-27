# Exercise real Velopack hooks only on a disposable Windows runner.
# This is an integration test. It installs and uninstalls LabelForge.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Version)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:LF_RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -notin @('push', 'workflow_dispatch')) {
    throw 'Installation tests require a disposable GitHub-hosted Windows runner.'
}

$install = Join-Path $env:LOCALAPPDATA 'LabelForge'
$data = Join-Path $env:LOCALAPPDATA 'LabelForge.UserData'
$extension = 'HKCU:\Software\Classes\.lfl'
$handler = 'HKCU:\Software\Classes\LabelForge.Label'
foreach ($path in @($install, $data, $extension, $handler)) {
    if (Test-Path -LiteralPath $path) { throw "Expected an empty test profile. Found $path." }
}

function Assert-Equal([string]$What, [string]$Actual, [string]$Expected) {
    if ($Actual -cne $Expected) { throw "$What expected '$Expected', got '$Actual'." }
}

function Get-Digest([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Invoke-Checked([string]$File, [string[]]$Arguments, [int]$ExpectedExit = 0) {
    # The installer and app are GUI executables. Wait for the exact process
    # and quote each argument, including project paths with spaces.
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = 'Hidden'
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        if (-not $process.WaitForExit(120000)) { throw "Timed out running $File $Arguments" }
        Assert-Equal "$File $Arguments exit code" $process.ExitCode $ExpectedExit
    } finally {
        $process.Dispose()
    }
}

function Assert-Installed([string]$Release, [string]$Revision) {
    $manifest = [xml](Get-Content -LiteralPath (Join-Path $current 'sq.version') -Raw)
    Assert-Equal 'Installed package' $manifest.package.metadata.version $Release
    foreach ($name in @('App', 'Core', 'Mcp')) {
        $dll = Get-Item -LiteralPath (Join-Path $current "LabelForge.$name.dll")
        Assert-Equal $name $dll.VersionInfo.ProductVersion "$Release+$Revision"
    }
    Assert-Equal 'File type' (Get-Item -LiteralPath $extension).GetValue('') 'LabelForge.Label'
    $command = (Get-Item -LiteralPath "$handler\shell\open\command").GetValue('')
    Assert-Equal 'Open command' $command ('"{0}" "%1"' -f $app)
    Write-Host "Verified $Release+$Revision and .lfl registration at $app"
}

function Assert-ShellOpen([string]$Project, [string[]]$Previous = @()) {
    # Let Windows choose the handler. The title and recent list distinguish a
    # successful open from an app that started with an empty document.
    $info = [Diagnostics.ProcessStartInfo]::new($Project)
    $info.UseShellExecute = $true
    $process = [Diagnostics.Process]::Start($info)
    if ($null -eq $process) { throw 'The shell did not launch a new process.' }
    try {
        $title = "$([IO.Path]::GetFileName($Project)) - LabelForge"
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        do {
            if ($process.WaitForExit(250)) { throw "The app exited before opening $Project (exit $($process.ExitCode))." }
            $process.Refresh()
        } until ($process.MainWindowTitle -ceq $title -or [DateTime]::UtcNow -ge $deadline)
        Assert-Equal 'Shell executable' $process.MainModule.FileName $app
        Assert-Equal 'Open project title' $process.MainWindowTitle $title
        if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(30000)) {
            throw 'The installed app did not close normally.'
        }
        Assert-Equal 'Desktop exit code' $process.ExitCode 0
    } finally {
        $process.Dispose()
    }
    # A different file at each step prevents stale history from passing.
    $recent = Join-Path $data 'recent-files.json'
    $history = Get-Content -LiteralPath $recent -Raw | ConvertFrom-Json -NoEnumerate
    $expectedHistory = @($Project) + $Previous
    Assert-Equal 'Recent project count' $history.Count $expectedHistory.Count
    for ($i = 0; $i -lt $expectedHistory.Count; $i++) {
        Assert-Equal "Recent project $i" $history[$i] $expectedHistory[$i]
    }
    $protected[$recent] = Get-Digest $recent
    Assert-Preserved
    Write-Host "The Windows shell opened $title in $app"
}

function Assert-Removed {
    # The updater schedules its own removal after the uninstall hook returns.
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    while ((Test-Path -LiteralPath $update) -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 500
    }
    foreach ($path in @($app, $update, $extension, $handler)) {
        if (Test-Path -LiteralPath $path) { throw "Uninstall left $path behind." }
    }
}

function Assert-Projects([bool]$Candidate) {
    $output = Join-Path $scratch 'ordinary job.zpl'
    # A successful exit without a write must not reuse a previous export.
    [IO.File]::WriteAllText($output, 'before export')
    Invoke-Checked $app @('export', $ordinary, '--output', $output)
    if (-not [IO.File]::ReadAllText($output).Contains('^FDKEEP-001^FS')) {
        throw 'Missing v1 label text.'
    }
    $digest = Get-Digest $output
    $refused = if ($Candidate) { $ambiguous } else { $reviewed }
    Invoke-Checked $app @('export', $refused, '--output', $output) 2
    Assert-Equal 'Protected output' (Get-Digest $output) $digest
    $accepted = if ($Candidate) { $reviewed } else { $ambiguous }
    $digit = if ($Candidate) { 'Y' } else { 'N' }
    $barcode = Join-Path $scratch 'barcode.zpl'
    [IO.File]::WriteAllText($barcode, 'before export')
    Invoke-Checked $app @('export', $accepted, '--output', $barcode)
    if (-not [IO.File]::ReadAllText($barcode).Contains(",N,$digit^FD246810")) {
        throw "Unexpected Code 128 command for $accepted."
    }
    return $digest
}

function Assert-Preserved {
    foreach ($entry in $protected.GetEnumerator()) {
        Assert-Equal $entry.Key (Get-Digest $entry.Key) $entry.Value
    }
    Write-Host "Verified $($protected.Count) unchanged project and user files."
}

$revision = (git rev-parse HEAD)
Assert-Equal 'Source commit' $revision $env:GITHUB_SHA
$root = Split-Path -Parent $PSScriptRoot
$releaseDir = Join-Path $root 'artifacts/install-test'
$setup = Join-Path $releaseDir 'LabelForge-win-Setup.exe'
$full = Join-Path $releaseDir "LabelForge-$Version-full.nupkg"
$migrator = Join-Path $root 'artifacts/publish/win-x64/LabelForge.App.exe'
$previous = '0.10.0'
$previousRevision = '64ea96a2fbb4c261418a08620566ee29792ff7b8'
$scratch = (New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP 'LabelForge install test')).FullName
$oldSetup = Join-Path $scratch 'previous-Setup.exe'
$oldFull = Join-Path $scratch "LabelForge-$previous-full.nupkg"
$current = Join-Path $install 'current'
$app = Join-Path $current 'LabelForge.App.exe'
$update = Join-Path $install 'Update.exe'

foreach ($path in @($setup, $full, (Join-Path $releaseDir 'LabelForge-win-Portable.zip'))) {
    Write-Host "$(Get-Digest $path)  $([IO.Path]::GetFileName($path))"
}

# Never run a floating "latest" download. Update the baseline, revision and
# both digests together after a release.
$uri = 'https://github.com/HenriqueRicieri/LabelForge/releases/download/v0.10.0/LabelForge-win-Setup.exe'
Invoke-WebRequest -Uri $uri -OutFile $oldSetup -MaximumRetryCount 2
Assert-Equal 'Previous installer SHA-256' (Get-Digest $oldSetup) 'f8a830a62c64a556af5334fcd253726947505acbc8b672d3b2e06fe1096ff54e'

$ordinary = Join-Path $scratch 'ordinary label.lfl'
$upgraded = Join-Path $scratch 'after upgrade.lfl'
$rolledBack = Join-Path $scratch 'after rollback.lfl'
$ambiguous = Join-Path $scratch 'legacy barcode.lfl'
$reviewed = Join-Path $scratch 'reviewed barcode.lfl'
$label = '{"SchemaVersion":1,"Document":{"Elements":[{"$type":"text","Text":"KEEP-001"}]}}'
$legacy = '{"SchemaVersion":1,"Document":{"Elements":[{"$type":"barcode","Symbology":"Code128","Data":"246810","AddCheckDigit":true}]}}'
foreach ($path in @($ordinary, $upgraded, $rolledBack)) { [IO.File]::WriteAllText($path, $label) }
[IO.File]::WriteAllText($ambiguous, $legacy)
[IO.File]::WriteAllText($reviewed, $legacy.Replace('"SchemaVersion":1', '"SchemaVersion":2'))
$protected = @{}
foreach ($file in @($ordinary, $upgraded, $rolledBack, $ambiguous, $reviewed)) { $protected[$file] = Get-Digest $file }

Write-Host 'Clean installation of candidate'
Invoke-Checked $setup @('--silent')
Assert-Installed $Version $revision
$expected = Assert-Projects $true
Assert-Preserved
$settings = Join-Path $data 'user-settings.json'
[void][IO.Directory]::CreateDirectory($data)
[IO.File]::WriteAllText($settings, '{"CheckForUpdatesOnStartup":false}')
$protected[$settings] = Get-Digest $settings
Assert-ShellOpen $ordinary

Write-Host 'Uninstall candidate, then install the published baseline'
Invoke-Checked $update @('--silent', 'uninstall')
Assert-Removed
Assert-Preserved
Invoke-Checked $oldSetup @('--silent')
Assert-Installed $previous $previousRevision
$packages = @(Get-ChildItem -LiteralPath (Join-Path $install 'packages') -Filter '*-full.nupkg' -File)
Assert-Equal 'Installed full package count' $packages.Count 1
Copy-Item -LiteralPath $packages[0].FullName -Destination $oldFull
Assert-Equal 'Rollback package SHA-256' (Get-Digest $oldFull) '5721c9e7f10582e6e877f19cc2b967d82418ce346d1fab93943e013236e5cb03'
Assert-Equal 'Original v1 output' (Assert-Projects $false) $expected
Assert-Preserved

Write-Host 'Preflight with conflicting settings and an active legacy recovery'
$conflict = Join-Path $install 'user-settings.json'
[IO.File]::WriteAllText($conflict, '{"CheckForUpdatesOnStartup":true}')
$conflictDigest = Get-Digest $conflict
$legacyFolder = [IO.Directory]::CreateDirectory((Join-Path $install 'recovery')).FullName
$snapshot = Join-Path $legacyFolder 'test.recovery.json'
$envelope = @{ OriginalPath = $ordinary; Lfl = $label } | ConvertTo-Json -Compress
[IO.File]::WriteAllText($snapshot, $envelope)
$snapshotDigest = Get-Digest $snapshot
$lock = [IO.File]::Open((Join-Path $legacyFolder 'test.lock'), 'CreateNew', 'Write', 'Read')
try {
    Invoke-Checked $migrator @('--migrate-user-data') 1
    Assert-Equal 'Live recovery' (Get-Digest $snapshot) $snapshotDigest
    Assert-Equal 'Conflicting legacy settings' (Get-Digest $conflict) $conflictDigest
    Assert-Preserved
    $backup = Join-Path $scratch 'conflicting-settings.json'
    Move-Item -LiteralPath $conflict -Destination $backup
    $protected[$backup] = $conflictDigest
    Invoke-Checked $migrator @('--migrate-user-data') 1
} finally {
    $lock.Dispose()
}
Invoke-Checked $migrator @('--migrate-user-data')
Invoke-Checked $migrator @('--migrate-user-data')
if (Test-Path -LiteralPath $snapshot) { throw 'Legacy recovery did not move.' }
$protected[(Join-Path $data 'recovery/test.recovery.json')] = $snapshotDigest
Assert-Preserved

Write-Host 'Upgrade baseline to candidate'
Invoke-Checked $update @('--silent', 'apply', '--norestart', '--package', $full)
Assert-Installed $Version $revision
Assert-Equal 'Upgraded v1 output' (Assert-Projects $true) $expected
Assert-Preserved
Assert-ShellOpen $upgraded @($ordinary)
$copy = Join-Path $data 'recovery/reviewed.recovery.json'
$envelope = @{
    OriginalPath = $null
    Lfl = [IO.File]::ReadAllText($reviewed)
    ProtectedInputs = @($ambiguous)
} | ConvertTo-Json -Compress
[IO.File]::WriteAllText($copy, $envelope)
$protected[$copy] = Get-Digest $copy

Write-Host 'Rollback to the published full package'
Invoke-Checked $update @('--silent', 'apply', '--norestart', '--package', $oldFull)
Assert-Installed $previous $previousRevision
Assert-Equal 'Rolled-back v1 output' (Assert-Projects $false) $expected
Assert-Preserved
Assert-ShellOpen $rolledBack @($upgraded, $ordinary)
Invoke-Checked $update @('--silent', 'uninstall')
Assert-Removed
Assert-Preserved
Write-Host 'Installation, migration, update, rollback and uninstall checks passed.'
