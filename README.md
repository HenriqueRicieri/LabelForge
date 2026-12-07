# LabelForge

[![CI](https://github.com/HenriqueRicieri/LabelForge/actions/workflows/ci.yml/badge.svg)](https://github.com/HenriqueRicieri/LabelForge/actions/workflows/ci.yml)

LabelForge is a desktop application for designing Zebra labels visually and generating ZPL (Zebra
Programming Language) code. It also works the other way around: a live viewer where you edit ZPL and
watch the rendered label update in real time, fully offline. No cloud service, no Labelary
dependency.

![LabelForge visual designer](docs/images/designer.png)

![LabelForge offline ZPL viewer](docs/images/viewer.png)

## Status

Working desktop application under active development. The visual designer, offline ZPL viewer,
printing (TCP 9100 and Windows spooler), and ZPL/PNG/PDF export paths are implemented and covered
by over 1,600 automated tests plus a headless Avalonia E2E harness across eleven CI jobs.

Windows packaging via Velopack is automated via GitHub Releases (latest release `v0.10.0`,
including the companion `LabelForge.Mcp.exe` offline MCP server).
Physical printer output remains unverified because hardware is unavailable locally. See
[Project status](docs/STATUS.md) for verification details, [Feature reference](docs/FEATURES.md)
for the complete capability breakdown, [Release validation](docs/RELEASE-VALIDATION.md)
for candidate test records, [Roadmap](docs/ROADMAP.md) for open work, [Changelog](CHANGELOG.md)
for history, and [Documentation](docs/README.md) for the full index.

## What works today

- **Visual label designer**: Drafting-table workspace with centimeter rulers, pasteboard,
  alignment guides, smart snapping, optional design grid, groups, multi-select transforms,
  z-order management, cross-window clipboard, snapshot undo/redo, light and dark themes,
  `Insert > Grid / Table...` (`^GB`) layout helper, clickable Preflight panel with offline
  ZXing barcode decode check, quick-action bar, `Generated ZPL` line highlighting, and a live
  offline preview rendered off the UI thread.
- **Elements, barcodes and graphics**: Text (Zebra scalable font 0 and bitmap fonts A-H,
  `^FB` wrapping with line cap and justification), linear barcodes (Code 128, Code 39,
  EAN-13, UPC-A, ITF-14) with GS1-128 AI parsing (541-AI generated GS1 catalog) and quiet-zone
  checking, 2D codes (QR with GS1 Digital Link Sunrise 2027 builder, square and rectangular
  Data Matrix with GS1 DataMatrix support, PDF417), shapes (`^GB`, `^GE`, `^GD`), lines, and
  1-bit dithered images (embedded as `^GF` or deduplicated via `~DG`/`^XG`).
- **Offline ZPL viewer, virtual printer and diff**: Syntax-highlighted ZPL editor with hover
  command explanations, `^`/`~` command and `##` catalog/modifier autocomplete (`Ctrl+Space`),
  one-click lossless ZPL formatting, `Save`/`Save As` (`Ctrl+S`), PNG/PDF export, CSV preview and
  template CSV export, clickable `Go to line...` diagnostics, live offline rendering via internal
  `LabelForge.ZplEngine`, auto-sizing from `^PW`/`^LL`, multi-label block selector, local
  TCP 9100 Virtual Zebra printer (`~HS`/`~HI` capture list), offline two-label 3-color overlay
  and ZPL diff, one-click `Open in Viewer` / `Edit in Designer`, `File > Import ZPL`, and
  graphics extraction from existing ZPL files.
- **Templates, variables and CSV batching**: Auto-discovered `##MARKER##` placeholders (or
  custom delimiters), script-macro preview samples (`##@Class.Method(...)##`) and safe modifier
  formatting (`@dd/MM/yyyy`, `@0,000`, `@SUBSTRING(1,10)`), counters (`^SN` serialization or
  host-expanded jobs), PC and printer-clock (`^FC`) date/time variables, imported field catalogs
  and script signature completion with a searchable Data-tab quick-insert palette, Designer CSV
  record browser (UTF-8 and CP1252) and saved test-data scenarios (`Record 1 / N`,
  `Check all rows`), plus per-label job settings (`^PQ`, `^MD`, `^PR`).
- **Media, firmware, export and printing**: Built-in catalog of 797 Zebra media specs plus
  custom presets, 203/300/600 dpi printer profiles with `~HI` firmware identification and
  firmware-gated checks, UTF-8 (`^CI28`) or Legacy CP850 (`^CI0` + `^FH_`) text encoding,
  die-cut and continuous rolls, exact-physical-size PNG/PDF export, template vs print-job ZPL
  export, TCP 9100 and Windows spooler (`RAW`) printing with per-job `Test print` draft stamp,
  local print log (`File > Print Log...`), and headless CLI `print`/`export`.
- **Safety, AI tooling and packaging**: Atomic `.lfl` saves, crash recovery snapshots,
  rotating local crash logs (`Help > Open Logs Folder`, `Help > Copy Diagnostic Info`), start
  screen with starters and recents, offline `LabelForge.Mcp` stdio server (with `--attach`
  live bridge and `compare_with_image` photo-to-label), opt-in DPAPI-backed in-app Assistant
  tab, and automated Velopack Windows releases with silent daily update checks.

See [Feature reference](docs/FEATURES.md) for full details on gestures, shortcuts, encoding,
GS1-128 validation, dithering modes and print safety checks.

## Not yet built

- Complete ZPL-to-model import. Import supports `^FB`/`^TB` text blocks, `^FR` reverse fields,
  `^SN` counters, `^FC` printer-clock fields, and built-in fonts 0 and A-H. Remaining gaps
  include downloaded fonts and stored formats (`^DF`/`^XF`). Unsupported fonts fall back to
  font 0 with a warning; graphics stored only on the printer cannot be recovered.
  Import reports unmodelled commands and missing resources.
- The full variable-data system. Samples, counters, and date/time sources exist today; per-variable
  prompts and input rules (pick lists, masks, lengths) are future work, as is storing the layout on
  the printer (`^DF`/`^XF`) so a batch sends only its data.
- User-facing string localization. The app ships English only; strings are currently inline and will
  be extracted to resource files later.

## Tech stack

- C# on .NET 10.
- Avalonia UI 12 for a cross-platform desktop shell (Windows first), MVVM via CommunityToolkit.Mvvm.
- AvaloniaEdit with a custom ZPL syntax highlighter for the viewer.
- Internal MIT-derived SkiaSharp-backed `LabelForge.ZplEngine` for offline ZPL rendering, behind a swappable `IZplRenderer` interface (zero `SixLabors.ImageSharp` dependency).
- SkiaSharp 3 for rendering and PDF export.

The label document model and the ZPL generator are our own code. Offline rendering is reused behind
an interface so it can be fixed, forked, or replaced without touching the rest of the app.

## Build and run

Requires the .NET 10 SDK. From the repository root:

```powershell
dotnet build LabelForge.sln
dotnet run --project src/LabelForge.App
dotnet test LabelForge.sln
```

Use `--project src/LabelForge.App` to launch the desktop app. The
[development guide](docs/DEVELOPMENT.md) covers Release builds, the separate UI
harness, architecture and Windows packaging.

### Command-line printing and batch export

LabelForge also runs headless for scripted printing and CSV batch jobs (every CSV row is
validated before any ZPL is written or sent):

```powershell
LabelForge.App.exe print label.lfl --printer tcp:192.168.1.50:9100 --data rows.csv --copies 2
LabelForge.App.exe print label.lfl --printer "ZDesigner ZD421" --data rows.csv
LabelForge.App.exe export label.lfl --data rows.csv --output batch.zpl
```

Exit codes: `0` ok, `1` bad arguments, `2` bad input file, `3` CSV or data validation error (nothing sent), `4` printer unreachable or send error.

### Offline MCP server (AI assistants)

`src/LabelForge.Mcp` is a headless, offline Model Context Protocol (MCP) server over stdio
wrapping `LabelForge.Ai` and `LabelForge.Core` with zero network calls and no API keys required.
Windows releases bundle `LabelForge.Mcp.exe` alongside `LabelForge.App.exe`, or you can run it
from source:

```powershell
dotnet run --project src/LabelForge.Mcp -c Release -- --root C:\path\to\labels
```

It exposes 15 headless tools (`create_label`, `edit_label`, `render_zpl`, `check_zpl`, `annotate_zpl`,
`zpl_to_label`, `label_to_zpl`, `verify_barcodes`, `compare_with_image`, `fill_template`,
`fill_from_csv`, `search_media`, `list_starters`, `get_schema`, `save_label`), 3 ZPL/preview guide
resources, and 5 workflow prompts (including `photo-to-label` for rebuilding a label from a photo
or scan). File paths are strictly confined to `--root`, and printing is never
exposed. Pass `--attach` and turn on `Tools > Allow AI control` (off by default) to connect
over a current-user-only local named pipe to the open Designer with 8 additional live tools
(`list_windows`, `get_open_label`, `get_selection`, `select`, `apply_ops`, `render_open_label`,
`open_file`, `save`), single-step undo per `apply_ops`, active-gesture protection, stale-epoch
rejection, and a clickable `AI connected` status bar indicator. In the desktop app, `Help > Connect an AI assistant...` (also under `Tools`) provides
ready-to-copy snippets for Claude Desktop and Claude Code.

An optional in-app **Assistant** tab in the Designer inspector (`AI20`) also lets you use your
own API key (Anthropic or OpenAI-compatible, encrypted locally with Windows DPAPI and never
saved in `.lfl` files or logs). Nothing is sent until you supply a key and click Send, a
disclosure line lists payload size and redaction state before each request, and every edit is
shown with a before/after preview and applied in a single undo step only when you click Apply.

Deterministic C# eval results (25 synthetic, photo-reconstruction, and adversarial tasks graded
purely by `LabelForge.Core`) are recorded in [docs/evals/README.md](docs/evals/README.md).

## Testing

The suite covers unit behavior (unit conversion, `^FH` escaping, check digits, barcode validation,
placement classification, snapping, alignment and distribution), golden ZPL generation, JSON
round-trips, printer validation, and a corpus smoke test that renders a committed set of synthetic
ZPL fixtures (and, when present, a local private corpus of real labels) without crashing. A headless
Avalonia harness under `tools/LabelForge.E2E` drives the designer end to end, including simulated
pointer input on the rulers and snap drags, and captures screenshots in both themes. CI runs build
and unit tests, the full designer harness in both themes, workspace layout, transform gestures,
centimeter units, viewer sizing, viewer layout and offline comparison checks on pushes
to main and pull requests targeting main. Failed UI runs retain their transcript and screenshots
for seven days.

Headless checks do not establish native display scaling or physical output.
The optional private corpus adds local cases, so CI and local totals differ.
See [Project status](docs/STATUS.md) for the dated verification baseline.

## Security, privacy and release verification

LabelForge runs offline by default with zero telemetry. See [SECURITY.md](SECURITY.md) for the
vulnerability reporting process, privacy policy, and release signing policy, and
[docs/CODE-SIGNING.md](docs/CODE-SIGNING.md) for GitHub Build Provenance Attestation verification,
checksums, and future Authenticode signing setup.

## License

Released under the MIT License. See LICENSE for the full text, and THIRD-PARTY-NOTICES.md for the
licenses of bundled dependencies.
