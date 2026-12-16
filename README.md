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

### SmartScreen and release verification

Windows release binaries are currently unsigned, so Windows SmartScreen may show an "Unknown publisher" prompt on first run (click **More info** and then **Run anyway**). Every release is built on GitHub-hosted `windows-latest` runners and ships with `SHA256SUMS.txt` and GitHub Build Provenance Attestations so you can verify downloads before running them:

```powershell
gh attestation verify LabelForge-win-Setup.exe --owner HenriqueRicieri
Get-FileHash LabelForge-win-Setup.exe -Algorithm SHA256
```

See [docs/CODE-SIGNING.md](docs/CODE-SIGNING.md) for full verification commands and Authenticode signing status.

## What works today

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

### Offline ZPL viewer and comparison

- Designer and Viewer each mark unsaved edits with an asterisk. Closing the window checks both tabs. Opening a file, a capture or a history entry prompts before replacing edited work.
- Syntax-highlighted ZPL editor with hover explanations for standard commands, offline `^`/`~` command and `##` catalog/modifier autocomplete (`Ctrl+Space`), lossless one-click `Format` (undoable with `Ctrl+Z`), `Save`/`Save As` (`Ctrl+S`), and clickable `Go to line...` diagnostics.
- Live offline rendering through the internal SkiaSharp-backed `LabelForge.ZplEngine`, auto-sizing from `^PW`/`^LL`, multi-label `^XA` block selector, exact-physical-size PNG and PDF export, and CSV row preview (`Data...` with template CSV export).
- One-click switching between `Open in Viewer` and `Edit in Designer`, plus `File > Import ZPL` and graphics extraction from existing ZPL files.
- On `main`, Ctrl-click rows in Elements to toggle objects or Shift-click for a range. Click a field in Generated ZPL or press Enter at the caret to select it. Hold Ctrl to add or remove the field and its group. F2 opens Properties for a single selection. Esc clears the Elements search without clearing the selection.
- On `main`, the Designer **Data** tab shows the preview file and record. To reuse them across labels, expand **CSV record preview** and select **Keep this CSV when switching labels**. Loading another CSV resets this choice. PNG and PDF exports use the selected row and label size at the start of each export.
- On `main`, set `LABELFORGE_HYBRID=1` before launch to try the split Designer. Use View to stack the panels. The app remembers panel preferences on normal exit. Launch without the variable for the default classic layout.
- In both layouts on `main`, selecting another element brings its name into view in Properties. Undo keeps your place when you stay on the same element.
- Built-in local TCP 9100 Virtual Zebra printer (`~HS`/`~HI` capture list) for inspecting raw print jobs from ERPs or Windows RAW queues without forwarding anything over the network.

![LabelForge offline ZPL viewer with syntax highlighting and CSV preview](docs/images/viewer.png)
*Offline ZPL Viewer with syntax-highlighted template markers, Format/Save controls, CSV record preview (`CSV 1/3`), and live rendering.*

- Offline two-label comparison (`Compare... > Compare with ZPL file...` or from any Virtual printer capture) with a 3-color pixel overlay (gray for matching pixels, blue for current only, red for other only), side-by-side view, whitespace-insensitive ZPL command diff, and best-effort template-marker value matching.

![LabelForge offline 3-color label overlay and ZPL diff](docs/images/compare.png)
*Offline 3-color pixel overlay and ZPL command diff highlighting a changed net weight and a shifted QR code.*

### Templates, CSV batching and printing

- Auto-discovered `##MARKER##` placeholders (or custom delimiters per label), script-macro preview samples (`##@Class.Method(...)##`), and safe preview/CSV modifiers (`@dd/MM/yyyy`, `@0,000`, `@SUBSTRING(1,10)`) that never mutate saved template markers.
- Counters (`^SN` serialization or host-expanded print jobs), PC and printer-clock (`^FC`) date/time variables, imported field catalogs and script signature completion, and a searchable quick-insert palette in the Data tab.
- Designer CSV record browser (UTF-8 and Windows-1252/CP1252), template CSV export, saved test-data scenarios (`Record 1 / N`, `Check all rows`), and per-label job settings (`^PQ`, `^MD`, `^PR`).
- Embedded catalog of 797 Zebra media specs plus custom presets, 203/300/600 dpi printer profiles with `~HI` firmware identification and firmware-gated warnings, UTF-8 (`^CI28`) or Legacy CP850 (`^CI0` + `^FH_`) encoding, and die-cut or continuous rolls.
- TCP 9100 and Windows `RAW` spooler printing with pre/post status checks, optional per-job `Test print` draft stamp, local print log (`File > Print Log...`), atomic `.lfl` saves, crash recovery snapshots, and rotating local crash logs (`Help > Open Logs Folder`, `Help > Copy Diagnostic Info`).

See [Feature reference](docs/FEATURES.md) for gestures, shortcuts, encoding details, GS1 validation, dithering modes, and print safety checks.

## Status

Active desktop application with automated Windows releases via Velopack (latest release `v0.10.0`). On `main`, the suite runs 1,650 Release unit tests (`-warnaserror`), 25/25 deterministic AI evals, and eleven CI jobs covering build, tests, and ten headless Avalonia UI regression scenarios.

Physical thermal printer output remains unverified because hardware is not available locally. Offline ZXing decode confirms bitmap readability and payload structure, not thermal print contrast or ANSI barcode grade.

See [Project status](docs/STATUS.md) for verification details, [Release validation](docs/RELEASE-VALIDATION.md) for native scaling records, [Roadmap](docs/ROADMAP.md) for open work, [Changelog](CHANGELOG.md) for history, and [Documentation](docs/README.md) for the full index.

## Current limits

- ZPL-to-model import covers `^FB`/`^TB` text blocks, `^FR` reverse fields, `^SN` counters, `^FC` printer-clock fields, built-in fonts `0` and `A`-`H`, barcodes, shapes, and embedded graphics. Downloaded fonts and stored formats (`^DF`/`^XF`) are not yet supported; unsupported fonts fall back to font `0` with a warning, and printer-resident graphics cannot be recovered from a source file.
- Preview samples, counters, and date/time sources work today, while per-variable operator prompts (pick lists, masks, length rules) and printer-stored formats (`^DF`/`^XF`) remain deferred.
- The UI ships in English only, and Windows is the only validated and packaged platform so far.

## Command-line printing and batch export

LabelForge runs headless for scripted printing and CSV batch jobs. Every CSV row is validated before any ZPL is written or sent:

```powershell
LabelForge.App.exe print label.lfl --printer tcp:192.168.1.50:9100 --data rows.csv --copies 2
LabelForge.App.exe print label.lfl --printer "ZDesigner ZD421" --data rows.csv
LabelForge.App.exe export label.lfl --data rows.csv --output batch.zpl
```

Exit codes: `0` ok, `1` bad arguments, `2` bad input file, `3` CSV or data validation error (nothing sent), `4` printer unreachable or send error.

## Offline MCP server and AI assistant

`src/LabelForge.Mcp` is a headless, offline Model Context Protocol (MCP) server over stdio wrapping `LabelForge.Ai` and `LabelForge.Core` with zero network calls and no API keys required. Windows releases bundle `LabelForge.Mcp.exe` alongside `LabelForge.App.exe`, or you can run it from source:

```powershell
dotnet run --project src/LabelForge.Mcp -c Release -- --root C:\path\to\labels
```

It exposes 15 headless tools (`create_label`, `edit_label`, `render_zpl`, `check_zpl`, `annotate_zpl`, `zpl_to_label`, `label_to_zpl`, `verify_barcodes`, `compare_with_image`, `fill_template`, `fill_from_csv`, `search_media`, `list_starters`, `get_schema`, `save_label`), 3 ZPL/preview guide resources, and 5 workflow prompts (including `photo-to-label` for rebuilding a label from a photo or scan). File access stays confined to `--root`, and printing is never exposed.

Pass `--attach` and enable `Tools > Allow AI control` (off by default) to connect over a current-user-only local named pipe to an open Designer window with 8 live tools (`list_windows`, `get_open_label`, `get_selection`, `select`, `apply_ops`, `render_open_label`, `open_file`, `save`), single-step undo per `apply_ops`, active-gesture protection, stale-epoch rejection, and a clickable `AI connected` status bar badge. In the app, `Help > Connect an AI assistant...` provides ready-to-copy configs for Claude Desktop and Claude Code.

An optional in-app **Assistant** tab in the Designer inspector also supports your own API key (Anthropic or OpenAI-compatible, encrypted locally with Windows DPAPI and never written to `.lfl` files or logs). Nothing leaves the machine until you enter a key and click Send; a disclosure line shows payload size and redaction state before each request, and proposed edits render a before/after preview that applies in one undo step only when confirmed.

Deterministic C# eval results (25 synthetic, photo-reconstruction, and adversarial tasks graded against `LabelForge.Core`) live in [docs/evals/README.md](docs/evals/README.md).

## Tech stack

- C# on .NET 10
- Avalonia UI 12 desktop shell with MVVM via CommunityToolkit.Mvvm
- AvaloniaEdit with a custom ZPL syntax highlighter and completion window for the viewer
- Internal MIT-derived, SkiaSharp-backed `LabelForge.ZplEngine` behind a swappable `IZplRenderer` interface (zero `SixLabors.ImageSharp` dependency)
- SkiaSharp 3 for rendering and exact-physical-size PDF export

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

A headless Avalonia harness under `tools/LabelForge.E2E` drives the Designer and Viewer end to end, including simulated pointer input on rulers and snap drags, and captures screenshots in both themes. CI runs `build-and-test` (Release build, unit tests, benchmark build, 25 deterministic evals, win-x64 publish with third-party notice verification, and `LabelForge.NativeQA --self-check`) alongside ten headless UI regression jobs on pushes to `main` and pull requests. Failed UI runs retain transcripts and screenshots for seven days.

Headless checks do not establish native display scaling or physical printer output. See [Project status](docs/STATUS.md) for the dated verification baseline.

## Security, privacy and release verification

LabelForge runs offline by default with zero telemetry. See [SECURITY.md](SECURITY.md) for vulnerability reporting, privacy policy, and release signing policy, and [docs/CODE-SIGNING.md](docs/CODE-SIGNING.md) for GitHub Build Provenance Attestation verification, checksums, and Authenticode signing setup.

## License

Released under the MIT License. See [LICENSE](LICENSE) for the full text, and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for bundled dependency and font licenses.
