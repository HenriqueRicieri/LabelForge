# LabelForge

[![CI](https://github.com/HenriqueRicieri/LabelForge/actions/workflows/ci.yml/badge.svg)](https://github.com/HenriqueRicieri/LabelForge/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/HenriqueRicieri/LabelForge)](https://github.com/HenriqueRicieri/LabelForge/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

LabelForge is a Windows-first desktop application for designing Zebra labels visually and generating ZPL (Zebra Programming Language) code. It also works the other way around: an offline ZPL editor and live previewer that renders labels locally without Labelary or any cloud service.

![LabelForge visual designer in light theme](docs/images/designer.png)

## Install

Prebuilt Windows (`win-x64`) packages are published on [GitHub Releases](https://github.com/HenriqueRicieri/LabelForge/releases/latest) (current release: `v0.10.0`). Both packages are self-contained and bundle the .NET runtime along with the companion `LabelForge.Mcp.exe` offline MCP server, so no separate .NET installation is required.

- **Windows installer (recommended)**: Download `LabelForge-win-Setup.exe` and run it. It installs per-user into `%LocalAppData%\LabelForge`, registers `.lfl` files, creates shortcuts, and checks GitHub Releases silently once a day for updates (`Help > Check for Updates` also runs on demand).
- **Windows portable**: Download `LabelForge-win-Portable.zip`, extract it to any folder, and launch `LabelForge.App.exe`.
- **User data location**: Settings, custom media presets, field catalogs, printer profiles, print logs, and crash recovery snapshots live in `%LocalAppData%\LabelForge.UserData`, outside the install folder, so updates and reinstalls keep your data intact.
- **Linux and macOS**: You can build from source with the .NET 10 SDK (see [Build from source](#build-from-source)), though only Windows is currently validated and packaged.

If an older installation still has settings or recovery snapshots inside
`%LocalAppData%\LabelForge`, [back up and migrate those files](docs/DEVELOPMENT.md#windows-packaging)
before running Setup. The stricter migration check is on `main`.

### SmartScreen and release verification

Windows release binaries are currently unsigned, so Windows SmartScreen may show an "Unknown publisher" prompt on first run (click **More info** and then **Run anyway**). Every release is built on GitHub-hosted `windows-latest` runners and ships with `SHA256SUMS.txt` and GitHub Build Provenance Attestations so you can verify downloads before running them:

```powershell
gh attestation verify LabelForge-win-Setup.exe --owner HenriqueRicieri
Get-FileHash LabelForge-win-Setup.exe -Algorithm SHA256
```

See [docs/CODE-SIGNING.md](docs/CODE-SIGNING.md) for full verification commands and Authenticode signing status.

## What works today

This overview describes `main`. For differences from the published Windows build, see [Project status](docs/STATUS.md) and the [unreleased changes](CHANGELOG.md#unreleased).

### Visual designer

- On `main`, select at least three movable items to distribute them horizontally or vertically. A group counts as one item. Locking any member keeps the group fixed.
- Drafting-table workspace with centimeter rulers (or exact printer dots), pasteboard area, smart alignment guides, snap toggles, optional design grid, groups, multi-select transforms, z-order controls, cross-window clipboard, snapshot undo/redo, and light/dark themes.
- Text using Zebra scalable font `0` and bitmap fonts `A` through `H`, with `^FB` wrapping, line caps, and justification.
- Linear barcodes (Code 128, Code 39, EAN-13, UPC-A, Interleaved 2 of 5 / ITF-14 with Mod-10) with GS1-128 AI validation backed by a 541-AI generated GS1 catalog and quiet-zone checks.
- 2D symbols: QR code (with GS1 Digital Link Sunrise 2027 builder), square and rectangular Data Matrix (with GS1 DataMatrix support), and PDF417.
- Shapes (`^GB`, `^GE`, `^GD`), straight lines, a `Insert > Grid / Table...` layout helper, and 1-bit dithered images (embedded via `^GF` or deduplicated via `~DG`/`^XG`).
- Click a field issue in Preflight to zoom to the selection and open its properties. The Designer keeps your selection and zoom after a correction.
- Offline ZXing barcode decode verification, live `Generated ZPL` line highlighting for selected elements, and background preview rendering.

![LabelForge dark theme with Preflight barcode verification and Generated ZPL](docs/images/designer-dark.png)
*Dark theme showing offline ZXing barcode decode verification in the Preflight panel alongside live Generated ZPL.*

### Read-only label library

In the Designer, open **File > Label library** and choose a folder. Browse
thumbnails of `.lfl`, `.zpl` and `.prn` files in its subfolders. Search by
relative path, label text, project field name, marker, ZPL command or issue
code. Select a result for the record, format and source excerpt when available.
The scan leaves your open design, recent files and originals untouched.

Enable **Use matching CSV files** to check `box.csv` beside `box.lfl` or
`box.zpl`. Captured `.prn` jobs always keep their original data. Choose
**Rescan** to compare with the last completed scan. Filter for new,
persistent, resolved or inconclusive results. Changing the folder or CSV
option starts a new comparison. Closing the window discards the report.
See [scan limits](docs/STATUS.md#corrections-on-main).

### Offline ZPL viewer and comparison

- Designer and Viewer each mark unsaved edits with an asterisk. Closing the window or installing an update checks both tabs. Opening a file, a capture or a history entry prompts before replacing edited work.
- On `main`, a project that changed on disk can be reloaded or saved as a separate copy. A recovered document without a verified original must be saved to a different file.
- On `main`, if a local ZPL file changed on disk, Viewer offers **Save a copy**, **Reload** or **Cancel**. Reload discards your edits. Save a separate copy when converting the file to UTF-8 or exporting a format from an imported file.
- Syntax-highlighted ZPL editor with hover explanations for standard commands, offline `^`/`~` command and `##` catalog/modifier autocomplete (`Ctrl+Space`), lossless one-click `Format` (undoable with `Ctrl+Z`), `Save`/`Save As` (`Ctrl+S`), and clickable `Go to line...` diagnostics.
- Live offline rendering through the internal SkiaSharp-backed `LabelForge.ZplEngine`, auto-sizing from `^PW`/`^LL`, multi-label `^XA` block selector, PNG and PDF export, and CSV row preview (`Data...` with template CSV export).
- On `main`, Viewer exports one selected format to PNG or PDF. It keeps the text, CSV row, dimensions and density selected when you start the export. Printing sends all formats in the reviewed job.
- One-click switching between `Open in Viewer` and `Edit in Designer`, plus `File > Import ZPL` and graphics extraction from existing ZPL files.
- On `main`, Ctrl-click rows in Elements to toggle objects or Shift-click for a range. Click a field in Generated ZPL or press Enter at the caret to select it. Hold Ctrl to add or remove the field and its group. F2 opens Properties for a single selection. Esc clears the Elements search without clearing the selection.
- In Designer on `main`, press **Ctrl+F** to find a field by name or content. Exact names come first. Press **Enter** or **Shift+Enter** to move between matches. Edit the position in the displayed units and scalable font height in printer dots without switching tabs. **F2** opens the full editor and **Esc** returns to the toolbar.
- On `main`, the Designer **Data** tab shows the preview file and record. To reuse them across labels, expand **CSV record preview** and select **Keep this CSV when switching labels**. Loading another CSV resets this choice. PNG and PDF exports use the selected row and label size at the start of each export.
- On `main`, set `LABELFORGE_HYBRID=1` before launch to try the split Designer. Use View to stack the panels. The app remembers panel preferences on normal exit. Launch without the variable for the default classic layout.
- In both layouts on `main`, selecting another element brings its name into view in Properties. Undo keeps your place when you stay on the same element.
- Built-in local TCP 9100 Virtual Zebra printer (`~HS`/`~HI` capture list) for inspecting raw print jobs from ERPs or Windows RAW queues without forwarding anything over the network.

![LabelForge offline ZPL viewer with syntax highlighting and CSV preview](docs/images/viewer.png)
*Offline ZPL Viewer with syntax-highlighted template markers, Format/Save controls, CSV record preview (`CSV 1/3`), and live rendering.*

- **Trace a mismatch offline** with `Compare... > Compare with ZPL file...` or a Virtual printer capture. File comparisons fill both templates with the same selected CSV row or sample data. Captures and `.prn` comparison files stay literal. A missing column makes the comparison inconclusive.
- The first difference across the job identifies the format, field and marker where possible. Follow the link to the command in the original editor text. The overlay shows the selected format (gray for shared ink, blue for current, red for other). Switch to side by side or open **Commands and values** for command changes and tentative marker matches. Matching previews cannot confirm physical output.

![LabelForge offline 3-color label overlay and ZPL diff](docs/images/compare.png)
*Offline 3-color pixel overlay and ZPL command diff highlighting a changed net weight and a shifted QR code.*

### Templates, CSV batching and printing

- Auto-discovered `##MARKER##` placeholders (or custom delimiters per label), script-macro preview samples (`##@Class.Method(...)##`), and safe preview/CSV modifiers (`@dd/MM/yyyy`, `@0,000`, `@SUBSTRING(1,10)`) that never mutate saved template markers.
- Counters (`^SN` serialization or host-expanded print jobs), PC and printer-clock (`^FC`) date/time variables, imported field catalogs and script signature completion, and a searchable quick-insert palette in the Data tab.
- Designer CSV record browser (UTF-8 and Windows-1252/CP1252), template CSV export, saved test-data scenarios (`Record 1 / N`, `Check all rows`), and per-label job settings (`^PQ`, `^MD`, `^PR`).
- On `main`, Viewer shows the CSV record or sample source, destination, total, bytes and full ZPL before printing **all formats**. A missing CSV column blocks sending. Captures and history open read-only with an option to edit a copy.
- On Windows, open **Viewer > Print... > Windows RAW**, choose an installed ZPL queue and review the job. No queue is selected automatically. **Refresh** checks the installed queues again. You can cancel during the check before sending. Once Windows takes the job, verify the printer before retrying an uncertain delivery. TCP/IP remains the default.
- Enter plain text in CSV cells and samples. On `main`, `LOTE_41` stays `LOTE_41` even in a `^FH_` field. For `São`, enter `São`. Typing `S_C6o` in a cell prints those five characters. Existing escapes in the ZPL template still work.
- Embedded catalog of 797 Zebra media specs plus custom presets, 203/300/600 dpi printer profiles with `~HI` firmware identification and firmware-gated warnings, UTF-8 (`^CI28`) or Legacy CP850 (`^CI0` + `^FH_`) encoding, and die-cut or continuous rolls.
- TCP 9100 printing with status checks, Windows `RAW` queues in Designer, Viewer (on `main`) and the CLI, label totals before sending, optional Designer `Test print` with preview values and a draft stamp, local print log with direct reprints (`File > Print Log...`), atomic `.lfl` saves, crash recovery snapshots (Designer, and Viewer on `main`), and rotating local crash logs (`Help > Open Logs Folder`, `Help > Copy Diagnostic Info`).

See [Feature reference](docs/FEATURES.md) for gestures, shortcuts, encoding details, GS1 validation, dithering modes, and print safety checks.

## Status

The [Windows release v0.10.0](https://github.com/HenriqueRicieri/LabelForge/releases/tag/v0.10.0) has an English UI. On `main`, choose English, Brazilian Portuguese or Spanish under `View > Language`.

Keep the original `.lfl` when switching versions. On `main`, Designer asks about ambiguous Code 128 check digits and opens a copy. Projects that store a `^FH` indicator or request Code 128 Mod 10 use [file version 2](docs/STATUS.md#project-compatibility), which `v0.10.0` cannot open.

See [Project status](docs/STATUS.md) for verified revisions and known issues, the [roadmap](docs/ROADMAP.md) for priorities, and the [documentation index](docs/README.md) for guides and historical records.

## Current limits

- ZPL-to-model import covers `^FB`/`^TB` text blocks, `^FR` reverse fields, `^SN` counters, `^FC` printer-clock fields, built-in fonts `0` and `A`-`H`, barcodes, shapes, and embedded graphics. Downloaded fonts and stored formats (`^DF`/`^XF`) are not yet supported; unsupported fonts fall back to font `0` with a warning, and printer-resident graphics cannot be recovered from a source file.
- Preview samples, counters, and date/time sources work today, while per-variable operator prompts (pick lists, masks, length rules) and printer-stored formats (`^DF`/`^XF`) remain deferred.
- Windows is the only packaged platform. Physical printer and scanner validation remains open. Offline barcode decoding checks the bitmap.
- In `v0.10.0`, clear or reload the CSV after opening a document and verify all formats before sending. Check values containing `^FH` escape sequences and wait for a PDF export to finish before resizing. See [known issues and precautions](docs/STATUS.md#known-issues-and-precautions).

## Command-line printing and batch export

**Use a separate output file.** In `v0.10.0`, export can overwrite an input and still report success. On `main`, an `--output` pointing to the project, template or CSV returns exit code 2. A separate local output is replaced atomically. Omit `--output` to write ZPL to stdout.

LabelForge runs headless for scripted printing and CSV batch jobs. It validates CSV rows before writing or sending ZPL.

With `--data`, supply the result of each script call in the CSV. For
`##@Label.Code(ID)@000##`, use the header `@Label.Code(ID)` or `Label.Code`.
The full header wins, even for an empty cell. A value of `7` prints as `007`.
On `main`, a missing column stops the batch with exit code 3. In `v0.10.0`,
check the exported ZPL first. The same omission can produce `000` or leave
the marker in the output. Omit `--data` to export the template with its markers.

```powershell
LabelForge.App.exe print label.lfl --printer tcp:192.168.1.50:9100 --data rows.csv --copies 2
LabelForge.App.exe print label.lfl --printer "ZDesigner ZD421" --data rows.csv
LabelForge.App.exe export label.lfl --data rows.csv --output batch.zpl
```

Exit codes on `main` are `0` success, `1` bad arguments, `2` bad input file,
`3` CSV or data validation error, `4` printer error before sending and `5`
uncertain delivery. **Check the printer before retrying code 5.** Part or
all of the job may already have printed. The published `v0.10.0` uses `4`
for both printer failures. A successful write confirms transport only.
On `main` a history write failure is reported separately. Do not resend a
job just because it is missing from the history.

## Offline MCP server and AI assistant

`src/LabelForge.Mcp` is a headless, offline Model Context Protocol (MCP) server over stdio wrapping `LabelForge.Ai` and `LabelForge.Core` with zero network calls and no API keys required. Windows releases bundle `LabelForge.Mcp.exe` alongside `LabelForge.App.exe`, or you can run it from source:

```powershell
dotnet run --project src/LabelForge.Mcp -c Release -- --root C:\path\to\labels
```

It exposes 15 headless tools (`create_label`, `edit_label`, `render_zpl`, `check_zpl`, `annotate_zpl`, `zpl_to_label`, `label_to_zpl`, `verify_barcodes`, `compare_with_image`, `fill_template`, `fill_from_csv`, `search_media`, `list_starters`, `get_schema`, `save_label`), 3 ZPL/preview guide resources, and 5 workflow prompts (including `photo-to-label` for rebuilding a label from a photo or scan). File access stays confined to `--root`, and printing is never exposed.

Pass `--attach` and enable `Tools > Allow AI control` (off by default) to connect over a current-user-only local named pipe to an open Designer window with 8 live tools (`list_windows`, `get_open_label`, `get_selection`, `select`, `apply_ops`, `render_open_label`, `open_file`, `save`). In the app, `Help > Connect an AI assistant...` provides ready-to-copy configs. Click the `AI connected` status bar badge to review the connection.

On `main`, read `get_open_label` before editing. Each live `apply_ops` requires the `epoch` of the reviewed label. Use the new epoch returned on success. After an edit, undo, redo or file change, read the label again and review the proposed change before retrying. A successful batch is one undo step. The bridge refuses edits during a gesture or save and refuses to open another file over unsaved edits.

For a lost reply, retry the same request with its original `idempotency_key`
if you supplied one. While the successful response is cached, `replayed: true`
identifies that earlier result. The operator may have undone it since then.
Read `get_open_label` for the current state. Use a fresh key for every new
proposal. Changing any arguments under a cached key returns `idempotency_conflict`.

An optional in-app **Assistant** tab in the Designer inspector also supports your own API key (Anthropic or OpenAI-compatible, encrypted locally with Windows DPAPI and never written to `.lfl` files or logs). Nothing leaves the machine until you enter a key and click Send; a disclosure line shows payload size and redaction state before each request, and proposed edits render a before/after preview that applies in one undo step only when confirmed.

Deterministic C# eval results (25 synthetic, photo-reconstruction, and adversarial tasks graded against `LabelForge.Core`) live in [docs/evals/README.md](docs/evals/README.md).
The [one-technician trial](docs/evals/TECHNICIAN-TRIAL.md) provides four synthetic tickets, a timing sheet and a checker for saved corrections in Designer and with MCP.

## Tech stack

- C# on .NET 10
- Avalonia UI 12 desktop shell with MVVM via CommunityToolkit.Mvvm
- AvaloniaEdit with a custom ZPL syntax highlighter and completion window for the viewer
- Internal MIT-derived, SkiaSharp-backed `LabelForge.ZplEngine` behind a swappable `IZplRenderer` interface (zero `SixLabors.ImageSharp` dependency)
- SkiaSharp 3 for rendering and PDF export

The label document model and ZPL generator are maintained directly in `LabelForge.Core`, keeping rendering isolated behind `IZplRenderer`.

## Build from source

Requires the .NET 10 SDK. From the repository root:

```powershell
dotnet build LabelForge.sln
dotnet run --project src/LabelForge.App
dotnet test LabelForge.sln
```

Use `--project src/LabelForge.App` to launch the desktop app. The [development guide](docs/DEVELOPMENT.md) covers Release builds, the headless E2E harness, architecture boundaries, and local Velopack packaging.

## Testing

The test suite covers unit behavior (unit conversion, `^FH` escaping, check digits, barcode validation, placement, snapping, alignment, distribution), golden ZPL generation, JSON round-trips, printer validation, and a corpus smoke test rendering committed synthetic ZPL fixtures (plus an optional private local corpus when present).

A headless Avalonia harness under `tools/LabelForge.E2E` drives the Designer and Viewer, including pointer input on rulers and snap drags, and captures screenshots in both themes. Failed UI runs retain transcripts and screenshots for seven days.

[CI](.github/workflows/ci.yml) runs the Release build, tests, benchmark build, 25 deterministic evals, Windows notice checks and the native QA self-check alongside twelve UI jobs. It runs on pushes and pull requests to `main`, except documentation-only ones. [Windows packaging](.github/workflows/release.yml) first runs it on the same commit with four more UI jobs for the dark theme.

Pushes to `main` and release builds also test an unsigned installer on a fresh Windows runner. The [installation checks](docs/DEVELOPMENT.md#windows-installation-test) cover migration, update from `v0.10.0`, rollback and uninstall.

Headless checks do not establish native display scaling or physical printer output. See [Project status](docs/STATUS.md) for the dated verification baseline.

## Security, privacy and release verification

LabelForge runs offline by default with zero telemetry. See [SECURITY.md](SECURITY.md) for vulnerability reporting, privacy policy, and release signing policy, and [docs/CODE-SIGNING.md](docs/CODE-SIGNING.md) for GitHub Build Provenance Attestation verification, checksums, and Authenticode signing setup.

## License

Released under the MIT License. See [LICENSE](LICENSE) for the full text, and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for bundled dependency and font licenses.
