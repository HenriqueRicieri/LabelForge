# Project status

On 2026-12-16, Designer and Viewer gained independent unsaved-work checks
for window close, print history, virtual captures and transfers between tabs.
Local ZPL writes use a temporary file in the destination directory. Storage
providers without a local path control how their streams commit writes.
A failed save keeps the editor open. The Viewer still writes UTF-8 without
a BOM, including for recovered Latin-1 input. Use Save As to keep the original.

On 2026-12-16, classic and split Designer each passed 15 diagnostic and
rendering checks. A delayed image and a delayed error were both discarded
after a new edit. A 100 x 60 mm export retained the requested PDF page size
and matched the reference PNG for the selected CSV row at 8 dots/mm while
the canvas switched to 70 x 30 mm at 12 dots/mm.

On 2026-12-16, classic and split Designer each passed nine Preflight checks.
An invalid EAN-13 opened in Properties with one click. Correcting its data
cleared the error and preserved selection and zoom. Native Windows captures
at 1024x640 and maximized showed the failed preview and error count together.

On 2026-12-16, classic and split Designer each passed 15 data context checks.
Switching labels with identical keys clears the CSV by default. Pinning keeps
the current record and discards validation results from the previous label.

On 2026-12-16, both Designer layouts passed 35 spacing checks each. A rotated
`^FT` text block snapped to a guide at 250 dots. Distribution between two `^FO`
boxes left gaps of 80 dots horizontally and 150 vertically. Undo and project
reopening preserved the expected coordinates. The Release suite passed 1,662 tests.

On 2026-12-16, the classic and split Designers each passed 62 headless property
checks at 1024x640. The checks cover a numeric edit and undo for each of the ten
element types, appearance controls, scrolling and a mixed group with one locked
member. Native Windows captures at 100% showed the newly selected text field's
name in the split inspector at 1024x640 and maximized.

On 2026-12-15, the opt-in split Designer passed 58 headless checks including
multi-selection, generated field navigation, reopening and simulated scale
changes at 100%, 125% and 150%. Classic layout passed 472 checks and outline
reordering passed 27. Native Windows captures showed two nonadjacent fields
selected at 1024x640 and maximized at 100% on one display.
The Release suite passed 1,662 tests. Classic remains the default.

Updated 2026-12-07. Milestones 1 (`v0.4.0`), 2 (`v0.5.0`), 3 (`v0.6.0`), 4 (`v0.7.0`), and
Milestone 5 (`v0.8.0`, `v0.9.0` and `v0.10.0`) are implemented on `main`, published on GitHub Releases,
and verified by 1,650 Release unit tests (`-warnaserror`), 25/25 deterministic evals, and
eleven CI jobs (including `ai-bridge` and `ai-assistant`).

LabelForge is a working Windows-first desktop application for designing Zebra labels
visually and previewing ZPL offline. The visual designer, offline ZPL viewer, internal
SkiaSharp-backed `LabelForge.ZplEngine` (zero `SixLabors.ImageSharp`), storage, printing,
CLI batching, offline MCP server, optional in-app Assistant, crash recovery and automated
Velopack GitHub Releases are implemented and tested.

## Implemented behavior

| Area | Current behavior |
| --- | --- |
| Designer | Text (fonts 0 and A-H, `^FB` wrapping with line cap and justification), linear barcodes (Code 128, Code 39, EAN-13, UPC-A, ITF-14 with Mod-10), QR (with GS1 Digital Link Sunrise 2027 builder), square and rectangular Data Matrix (with GS1 DataMatrix), PDF417, images (Atkinson/Stucki/Sierra dithering, threshold, invert, EXIF uprighting) and shapes (`^GB`, `^GE`, `^GD`, `Grid / Table` helper); groups, layers, alignment, guides, snapping, bounded undo/redo and OS clipboard |
| Workflow | Start screen, labeled creation rail with grouped 2D codes, place-and-type, repeat placement, Elements search, quick content editing, clickable Preflight panel with offline ZXing barcode decode check, quick Save/Undo/Redo/Open-in-Viewer bar, ZPL line highlighting for selected elements, F2, previous/next field navigation and unsaved-changes prompts |
| Workspace and units | Centered, bounded pasteboard work area, centimeters by default with exact printer-dot option, consistent dot-decimal UI formatting, outward selection handle clearance, stored printable values, centered rotations, stable anchor changes and text-axis/block resizing |
| Media and firmware | Embedded 797-item Zebra media catalog, user presets, continuous stock, corner radius, multi-across layouts, custom printer profiles with `~HI` firmware identification and manual-cited firmware-gated warnings, and UTF-8 (`^CI28`) or Legacy CP850 (`^CI0` + `^FH_`) text encoding |
| Data and batching | Configurable template markers, script-macro preview samples (`##@Class.Method(...)##`), safe preview/CSV modifier formatting (`@dd/MM/yyyy`, `@0,000`, `@SUBSTRING`), 541-AI generated GS1 catalog, field catalogs with rich autocomplete and Data-tab quick-insert palette, function-signature completion, preview samples, UTF-8/CP1252 CSV record browser and saved `.lfl` test-data scenarios (`Record 1 / N`, `Check all rows`), counters (`^SN`) and date/time sources (`^FC` or PC clock) |
| Viewer and import | Offline live preview via `LabelForge.ZplEngine`, selected-label sizing, multiple `^XA` blocks, classified diagnostics with clickable line navigation, ZPL command hover explanations, offline ZPL command (`^`/`~`) and `##` catalog/modifier autocomplete (`Ctrl+Space`), lossless ZPL formatting, `Save`/`Save As` (`Ctrl+S`), PNG/PDF export, CSV preview and template CSV export, local TCP 9100 Virtual Zebra printer capture, offline two-label 3-color overlay and ZPL diff, one-click Edit in Designer, embedded graphic import and magnified recalls |
| Output and CLI | TCP 9100 with status (`~HS`) and identity (`~HI`) readback, Windows RAW spooler, per-job `Test print` draft stamp, rotating local `File > Print Log...` with SHA-256 and Reprint, print job settings, label ZPL, exact print-job ZPL, PNG, exact-size PDF and headless CLI `print`/`export` |
| AI and MCP | Headless offline `LabelForge.Mcp` stdio server (15 tools including `compare_with_image` photo-to-label, 3 guides, 5 prompts, `--root` confinement, zero printing), opt-in `--attach` current-user-only named-pipe live bridge (8 live tools, 1-undo apply), `Help > Connect an AI assistant...`, and opt-in in-app **Assistant** tab with Windows DPAPI key storage and before/after 1-undo proposals |
| App and packaging | `.lfl` files and association, recent files, theme-aware crash recovery, local rotating crash logs (`Help > Copy Diagnostic Info`, `Help > Open Logs Folder`), light/dark themes, Help > About, silent daily startup update checks, GitHub Build Provenance Attestations, opt-in Authenticode signing workflow hooks, automated `.github/workflows/release.yml` and self-contained win-x64 Velopack packaging |

See the [Feature reference](FEATURES.md) for detailed behavior and [CHANGELOG.md](../CHANGELOG.md)
for release history.

## Verification

GitHub Actions runs eleven jobs on every push and pull request to `main` with warnings
treated as errors (`-warnaserror`):

- `build-and-test`: Release build, unit and fixture tests (public synthetic fixtures in CI; local runs also include an optional private corpus of 29 real production labels verified at 0.00% import round-trip pixel diff), 25/25 deterministic `LabelForge.Evals`, self-contained win-x64 publish + third-party notice verification (25 runtime packages, zero `SixLabors.ImageSharp`), and isolated `LabelForge.NativeQA --self-check`.
- Ten headless Avalonia E2E scenarios (`designer-light`, `designer-dark`, `workspace-layout`, `transform-gestures`, `cm-units`, `viewer-size`, `viewer-layout`, `viewer-compare`, `ai-bridge`, `ai-assistant`).
- Paint allocation check under the 70 KB per-frame budget (measured at ~6.4 KB per frame locally and in CI after ruler layout caching).

Risk-based native Windows checks on Windows 11 (build 26200) covered measured 1.0x, 1.25x
and 1.5x display scaling across light/dark broad and compact layouts, high-scale editing,
ruler guide gestures, save/reopen and exports. Full native/package evidence lives in the
[validation record](RELEASE-VALIDATION.md).

## Git and distribution

- Default branch `main`; tags `v0.2.0`, `v0.3.0`, `v0.5.0`, `v0.6.0`, `v0.7.0`, `v0.8.0`, `v0.9.0` and `v0.10.0` exist. Automated Windows releases publish `Setup.exe`, `Portable.zip`, Velopack feed files, `SHA256SUMS.txt` and GitHub Build Provenance Attestations on GitHub Releases via `.github/workflows/release.yml`.
- `scripts/pack-windows.ps1` builds self-contained win-x64 Velopack packages pinned to the .NET 10.0.13 runtime (including companion `LabelForge.Mcp.exe`), with runtime/font/native notice verification before packing.
- User data lives in `%LocalAppData%/LabelForge.UserData`, outside the installation directory.

## Known limits

- **English only:** UI strings are inline in code and views; `.resx` extraction is deferred.
- **Windows-first:** Linux and macOS behavior and packaging are unvalidated.
- **No physical printer validation:** Real printer and barcode-scanner checks are outside the current plan because hardware is unavailable locally. Network sends confirm byte delivery, and offline ZXing decode confirms bitmap readability and payload structure, not thermal print contrast/ANSI grade.
- **Renderer and font limits:** Font 0 uses a pinned preview substitute (Roboto Condensed). Bitmap fonts B/E/F/G/H use monospace approximations, and `^FC` printer-clock placeholders render literally offline because there is no printer RTC. Auto character width is an estimate; the printer chooses its default when width is omitted.
- **Partial ZPL import:** Import covers the supported document model. Downloaded fonts, stored formats (`^DF`/`^XF`) and resources held only in printer memory cannot be recovered from a source file.
- **Unsigned Windows binaries (`J12` deferred pending public adoption):** Windows releases are currently unsigned (SmartScreen may prompt on first run), with `SHA256SUMS.txt` and GitHub Build Provenance Attestations (`gh attestation verify`) provided on every release. SignPath Foundation declined the initial open-source application on 2026-12-07 due to early-stage public visibility and invited reapplication once community adoption grows.

See [Roadmap](ROADMAP.md) for upcoming work and completion criteria.
