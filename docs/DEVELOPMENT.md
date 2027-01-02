# Development guide

## Build and run

Use the .NET 10 SDK. Windows is the current development and CI target.
From the repository root:

```powershell
dotnet restore LabelForge.sln
dotnet build LabelForge.sln --configuration Release --no-restore
dotnet test LabelForge.sln --configuration Release --no-build --verbosity minimal
dotnet run --project src/LabelForge.App
```

The solution includes Core, App, ZplEngine, Ai, Mcp and unit tests. Build the
E2E harness, native QA, evaluation and benchmark tools separately.

## Code map

| Path | Responsibility |
| --- | --- |
| `src/LabelForge.Core/Model` | Documents, bounds, font metrics and element resizing |
| `src/LabelForge.Core/Editing` | Snapping, alignment, selection, spacing, z-order and undo |
| `src/LabelForge.Core/Zpl` | Our generator and ZPL readers/scanners |
| `src/LabelForge.Core/Rendering` | Renderer interface, offline adapter and pinned font |
| `src/LabelForge.Core/Io`, `Imaging`, `Export` | Storage, ZPL import/encoding, graphics and exports |
| `src/LabelForge.Core/Templating`, `Fields`, `Starters` | Markers, catalogs and density-aware starters |
| `src/LabelForge.Core/Printers`, `Printing`, `Media` | Printer/stock definitions, jobs and transports |
| `src/LabelForge.ZplEngine` | In-repository offline ZPL renderer |
| `src/LabelForge.Ai`, `src/LabelForge.Mcp` | Document operations and offline MCP server |
| `src/LabelForge.App/Localization`, `Resources` | Language selection and localized strings |
| `src/LabelForge.App/ViewModels` | Commands and observable editor state |
| `src/LabelForge.App/Views`, `Controls` | Layout, focus, canvas input and rendering |
| `src/LabelForge.App/Services` | Settings, recovery, clipboard and file association |
| `tests/LabelForge.Tests` | Unit tests, golden output, serialization and corpus fixtures |
| `tools/LabelForge.E2E` | Headless UI assertions and screenshots |
| `tools/LabelForge.NativeQA` | Native production editor with isolated stores and actual display-scaling records |
| `tools/LabelForge.Bench` | Rendering measurements |
| `scripts` | Packaging, catalog export and driver fixture capture |

App dependencies include Avalonia 12.1.0, AvaloniaEdit 12.0.0, CommunityToolkit.Mvvm
8.4.2 and Velopack 1.2.0. Core references [LabelForge.ZplEngine](adr/0001-renderer-independence.md).
Check the project files for exact package versions.

## Boundaries to preserve

- Choose the lowest safe `.lfl` version on each save. Preserve the frozen
  v1 document byte for byte. A stored `FieldHexIndicator` or an explicit
  Code 128 `AddCheckDigit` request requires v2. A v1 Code 128 request needs
  [review](STATUS.md#project-compatibility) before any output.
- Keep local source paths in the recovery store, outside the shared project.
  Persist the restored session before discarding the abandoned snapshot.
- Core owns document/editing math without Avalonia dependencies. The canvas maps input
  to Core operations. Menus, shortcuts and context menus share commands.
- Use CommunityToolkit observable-property/command generators and typed compiled
  bindings. View/VM names stay paired for `ViewLocator`. Pass collaborators through
  constructors without a DI container.
- Element coordinates use printer dots; document dimensions use millimeters; UI
  measurements default to centimeters. Unit switches and display normalization
  must not change the label or add undo steps.
- Layout, search, creation mode and overlays are view/session state. Element/print
  settings and document guides belong to the document.
- Cancelling a gesture restores its captured start. A press or return to the start
  creates no change. Text blocks restore font dimensions and wrapping width.
  Text edge handles apply size limits only to the resized dimension; they preserve
  untouched imported values even outside the inspector's editing range.
- Ruler guide insertion rounds only once, to the nearest printer dot. The menu
  displays the stored dot position as centimeters; double click uses the same rule.
- Permanent guide drags use the captured pointer offset and final release position.
  Release on the corresponding ruler removes the guide; Escape restores the starting
  position without a document edit or undo step. A nearby click must not move it.
- Font changes retain `FontWidthDots = 0` when Auto is selected. Explicit
  bitmap widths still snap to the selected font cell.
- `FontWidthDots = 0` omits width from ZPL; the printer chooses its default and the
  preview estimates it. New fields/starters specify width; old saved values stay intact.
  Font 0's pinned preview typeface remains a substitute.
- Preview uses our generator and `IZplRenderer`, off the UI thread, with one active
  render and the latest waiting request. Keep network rendering out of the default path.
- Marker parsing uses the shared scanner and configurable delimiters. Preserve
  markers on template save and normal Designer print. A Designer test print
  fills preview values. Direct Reprint sends stored bytes. Test these paths
  separately, including legacy encodings.
- Printing and print-job export share a builder. TCP readback is a status snapshot;
  successful byte delivery is not confirmation that a physical label printed.
- Ruler labels cache `TextLayout` objects, bounded to 128 entries with disposal on
  eviction and canvas detachment. Caching `FormattedText` alone still reformats
  its lines during drawing. Canvas quiet-zone outlines query selected symbols;
  the warning list retains the complete report.
- Harness stores must be injectable and use scratch paths.

## UI regressions

Build the harness separately and run the relevant scenarios:

```powershell
dotnet build tools/LabelForge.E2E --configuration Release
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- ui-layout
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- hybrid
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- recovery-ui
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- transform-gestures
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- cm-units
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- viewer-size
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- viewer-layout
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- viewer-compare
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- designer synthetic
dotnet run --project tools/LabelForge.E2E --no-build --configuration Release -- designer dark synthetic
```

The experimental Designer layout uses the same document and commands. Set
`LABELFORGE_HYBRID=1` in the app process environment to try it. Restart without
the variable to restore the default layout. The split view puts Elements on the
left and generated ZPL below the canvas. Use **View > Stack panels on the right**
to move Elements back to the inspector. Use `hybrid` by itself or before `data-context`
or `diagnostics` to exercise the split layout in the harness. Additional
focused modes include `localization`, `print-jobs` and `unsaved-changes`.

`designer` also accepts `part=editing`, `part=canvas`, `part=assets`,
`part=gestures` or `part=workspace` to run one part on a fresh shell. Without
it, all five run in order. Transform gestures belong to `part=gestures`; printer
status and unsaved changes belong to `part=workspace`.

CI runs fourteen UI jobs alongside build-and-test. Five of them run one
Designer part each, in the light theme. The release workflow adds
five more for the dark theme. The workspace-layout job runs `ui-layout`. The
workspace-data job runs data context and diagnostics in both layouts, then localization.
`ui-layout` includes the six checks available separately as `recovery-ui`.
The harness also supports the focused commands listed in `Program.cs`.

Pushes and pull requests to `main` run the matrix, unless they only change
`docs/`, `README.md`, `CHANGELOG.md` or `SECURITY.md`. The release workflow always
calls it on its own commit, dark theme included, before packaging. Failed UI runs retain
the transcript and screenshots for seven days.

Check the process exit code and graded summary. A leftover PNG is not evidence of a
pass. Only assertions routed through grading helpers affect the summary. Compare
changed behavior against its preceding transcript, normalize volatile paths/timestamps
only and inspect screenshots for layout changes. Bug regressions must fail on the old
behavior before the fix. Prefer checks that establish a contract over tests that repeat
implementation details.

Unit tests always use committed synthetic fixtures; an optional private corpus adds
local cases, so CI/local counts differ. Designer `synthetic` mode forces the public
fixture. Comparison checks inject the offline engine; tests do not require Labelary.

Native DPI evidence must record the app's actual RenderScaling alongside the
Windows scale selection and window dimensions. A Windows setting or a headless
layout pass alone does not establish coverage at 125% or 150%. Record which
workflow ran in each combination rather than applying one session to the matrix.

The existing E2E runner remains the automated UI regression suite. For native
measurements, build `tools/LabelForge.NativeQA` in Release and open its executable
through the desktop. The tool uses the production UI with isolated stores and a
measurement panel; it does not automate the full editing matrix or install the app.
Its `--self-check` mode runs 15 headless bootstrap/storage checks in build-and-test.
Those checks verify the tool, not native scaling. Rebuild after committing so
recorded source versions identify the tested commit. See the
[native QA guide](../tools/LabelForge.NativeQA/README.md) for records and usage.

## Git and documentation

Validated completed improvements go directly to `main` under the maintainer's current
workflow. Use a branch or PR when requested or required by protection. Review the diff,
run appropriate checks, commit with a plain descriptive message, push and inspect CI.
Do not include generated-attribution trailers or unrelated working-tree changes.

The [documentation index](README.md) maps current public records. Local planning
files stay ignored; do not force-add them. Customer labels, private screenshots and
machine-specific context stay local. Shared fixtures, screenshots and external
renderer comparisons use synthetic labels.

Docs-only changes need content/link checks and diff review. Run the designer locally
when behavior changes. Status must distinguish inspected CI evidence from local runs.

## Windows packaging

User data lives in `%LocalAppData%/LabelForge.UserData`, outside the Velopack
installation directory `%LocalAppData%/LabelForge`. Normal startup migrates known
legacy JSON files, local stores and abandoned recovery snapshots without replacing
newer data. Live recovery sessions are left alone; close all instances before
upgrading.

Before upgrading a build that stores data inside the installation directory,
close all instances and back up that directory's user JSON files and recovery
folder. From a separate folder, use the migration command from a portable build
that includes the check on `main`. Pipe the output so PowerShell waits for the
desktop executable.

```powershell
& '<portable-folder>/current/LabelForge.App.exe' --migrate-user-data 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Resolve the migration errors before installing.' }
```

The command exits without opening a window. On `main` it returns 1 if it cannot
check or move the legacy data, or if any of `recent-files.json`,
`user-settings.json`, `user-media.json`, `field-catalogs.json`,
`user-printers.json`, `print-log.jsonl`, `print-log.1.jsonl`, `ai-secrets.dat`,
files under `print-log-jobs`, `virtual-printer-captures` or `logs`, or
`recovery/*.recovery.json` remain in the installation folder. This includes
live, unreadable or conflicting snapshots. A successful move of another file
is retained. Close running instances, compare conflicting copies, and keep
unresolved files in a safe location outside the installation folder. Rerun
the command and verify the expected files under `LabelForge.UserData` before
running Setup. It cannot recover data that a previous installer already erased.

Run Setup and test `.lfl` opening from ordinary Explorer. A packaged development
host can expose a different filesystem or registry view. Confirm the installed
app's source version in Windows file properties and record the launched process
path. The [0.4.0 validation record](RELEASE-VALIDATION.md) is a historical
example. See [project status](STATUS.md) for the reviewed revision.

The script uses a self-contained win-x64 publish with trimming disabled. Install
the Velopack CLI once if absent, then pass the intended release version:

```powershell
dotnet tool install --global vpk --version 1.2.0
powershell -ExecutionPolicy Bypass -File scripts/pack-windows.ps1 -Version x.y.z
```

Replace `x.y.z` with the chosen version. Output goes to `artifacts/publish/win-x64`
and `artifacts/releases`. Omitting `-Version` uses the version in
[the app project](../src/LabelForge.App/LabelForge.App.csproj). An override
applies to the app publish and package. The publish includes
the project license, font OFL and the `licenses` directory. Packaging checks the
published dependency versions against [the reviewed inventory](../licenses/manifest.json)
and verifies the original notice bytes before running Velopack. To check an existing
publish, run `scripts/check-third-party-notices.ps1 -PublishDirectory <publish-folder>`.
Update the inventory and source texts when a dependency changes. Git preserves the
upstream text bytes; avoid line-ending conversion when editing those files.

The inventory covers runtime packages, the self-contained .NET runtime and
embedded fonts. A separate native inventory covers Windows dependencies
and the exact WebView2 static loader. Packaging verifies
the pinned vpk 1.2.0 packer and its three x86 helper inputs, then calls that verified
entry point directly; a newer global shim does not select a different packer.
`-VelopackDirectory` accepts an extracted reviewed tool package when needed.

Velopack rejects versions already present in its output directory. To rebuild a local
candidate, use a fresh folder with `-OutputDirectory artifacts/releases/candidate-name`.
Relative output paths resolve from the repository root; previous packages are preserved.
Record the source commit, checksums, CI run and install results in a dated
candidate record linked from [status](STATUS.md). Building a package leaves
installation, upgrade and publication as separate steps. Follow the
[release checks](ROADMAP.md#release-checks) for the candidate.

Setup shows `scripts/installer-splash.png` while it installs. It is generated from
the app icon by `scripts/make-installer-splash.ps1`; rerun that script after the
icon or the name changes and commit the new image.

### Checking the Velopack Rust notices

The [Rust review](../THIRD-PARTY-NOTICES.md#rust-standard-library) applies to
the pinned x86 inputs in [the native inventory](../licenses/native-manifest.json).
To repeat it with Python 3.11 or newer, run the following from the repository
root. The first command downloads five pinned files into `artifacts/velopack-rust`.
The second works offline. Use `--cache <folder>` for an existing set of files.

```powershell
python scripts/verify-velopack-rust.py --download
python scripts/verify-velopack-rust.py
```

The script checks package hashes, the compiler marker in the x86 static
library, the Rust channel and archive revisions, and the original notice
bytes. It reads the archives without running their contents. Normal packaging
uses the local inventory and does not run this download step.

On a Velopack change, first confirm that the
[Windows workflow](https://github.com/velopack/velopack/blob/f2edcbcafb81da5b3c884aaea330e225ad91d8b6/.github/workflows/build-rust.yml#L22-L39)
still builds the helpers and library together. Trace the artifacts through
[packaging](https://github.com/velopack/velopack/blob/f2edcbcafb81da5b3c884aaea330e225ad91d8b6/.github/workflows/build-packages.yml#L34-L91)
and [release](https://github.com/velopack/velopack/blob/f2edcbcafb81da5b3c884aaea330e225ad91d8b6/.github/workflows/release.yml#L39-L75)
at the new revision. Recheck the target and features. For 1.2.0, the command
below ran in the matching `rust-src` archive's `lib/rustlib/src/rust/library`
directory with the 2026-06-03 nightly Cargo and rustc. Its registry entries
are recorded in `rustStandardLibrary.registryCrates`. The verifier uses that
reviewed list, so refresh it when the toolchain or target changes.

```powershell
cargo tree --frozen --target i686-win7-windows-msvc -e normal,build -p core -p alloc -p std -p panic_abort --features std/backtrace,std/panic-unwind
```

### Windows installation test

On pushes to `main` and calls from the release workflow, the `windows-install`
job builds a separate unsigned QA package from the checked-out revision.
Pull requests skip this job. The [test](../scripts/test-windows-install.ps1)
requires a disposable GitHub-hosted Windows runner with an empty LabelForge
profile. It installs and removes real software and changes per-user file
associations. Keep it off development and production machines.

The test checks a clean install, the installed versions, the `.lfl` open
command and CLI exports using paths with spaces. It then uninstalls, installs
`v0.10.0` and exercises the migration command with a conflict and a live
recovery session. It applies the new full package, rolls back using the
previous full package and uninstalls again.

After clean installation, upgrade and rollback, the test asks the Windows
shell to open a different `.lfl` by its path alone. It verifies the process
path, window title, clean exit and full recent-file list. SHA-256 checks
protect projects, settings, recovery files and the saved history between
launches. Startup update checks are disabled for these launches.

When advancing the baseline, update the pinned release URL, revision and
SHA-256 values for both the installer and full package together. Revisit
the expected project behavior and choose a newer QA version in
[CI](../.github/workflows/ci.yml). The job logs the QA package digests.
Repeat the checks on the actual release artifacts, including a double-click
in Explorer and update detection. The job supplies package paths directly to
the updater.

### Updates

Installed copies check stable GitHub Releases silently at startup at most
once per 24 hours when `Help > Check for updates on startup` is enabled.
`Help > Check for Updates` requests a check on demand. Portable and
development builds skip the update service. The app asks before restarting
and checks for unsaved work. The harness uses a fake source (`UpdateChecks`).

The [release workflow](../.github/workflows/release.yml) waits for
[CI](../.github/workflows/ci.yml) to pass on the selected commit. A manual
run on a branch or tag builds an unsigned candidate using the supplied
version or the app project version. Only a push of a `v*` tag requests
signing when configured and publishes a GitHub Release. Keep the Velopack
feed and matching packages from the same build together on the release.
Verify update detection from an installed copy of the previous version.
