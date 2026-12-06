# Project status

Updated 2026-12-06. Milestones 1 (`v0.4.0`), 2 (`v0.5.0`), 3 (`v0.6.0`), 4 (`v0.7.0`
machine `.lfl` JSON Schema, atomic `DocumentOps`, offline `LabelForge.Mcp` stdio server
bundled in the Windows package, `Help > Connect an AI assistant...`, and deterministic
`tools/LabelForge.Evals` suite), and Milestone 5 `J11` (internal SkiaSharp-backed `LabelForge.ZplEngine` removing
`SixLabors.ImageSharp` and all six NuGet audit suppressions), `AI10`-`AI12` (local
current-user-only named-pipe live bridge via `Tools > Allow AI control` and
`LabelForge.Mcp --attach`), and `AI30` (photo-to-label `compare_with_image` tool, `photo-to-label` prompt, and 5
degraded-photo evals), plus `AI20`-`AI21` (opt-in provider-agnostic in-app Assistant panel with
Windows DPAPI key storage and before/after 1-undo proposals), `J12` SignPath Foundation policy
and release workflow hooks, and modular decomposition of `ZplDocumentImport` and
`DesignerCanvas` are implemented on `main` and verified by 1,605 unit tests, 25/25
deterministic evals, and headless Avalonia E2E checks (including `ai-bridge` and
`ai-assistant`).
Latest installed release candidate baseline:
[`a774020`](https://github.com/HenriqueRicieri/LabelForge/commit/a77402064a824c0f1a15ef56c08deb0debbdde99)
(2026-10-25).

LabelForge is a working Windows-first desktop application for designing Zebra labels
visually and previewing ZPL offline. Core designer, offline viewer, storage, printing,
exports, starter gallery, crash recovery and Velopack packaging are implemented and
tested. Current use is internal; no public GitHub release has been published yet.

## Implemented behavior

| Area | Current behavior |
| --- | --- |
| Designer | Text, linear barcodes, QR, Data Matrix, PDF417, images (with Atkinson/Stucki/Sierra dithering, threshold, invert and EXIF orientation) and shapes; groups, layers, alignment, guides, snapping, bounded undo/redo and OS clipboard |
| Workflow | Start screen, labeled creation rail with grouped 2D codes, place-and-type, repeat placement, Elements search, quick content editing, clickable Preflight panel, quick Save/Undo/Redo/Open-in-Viewer bar, ZPL line highlighting for selected elements, F2, previous/next field navigation and unsaved-changes prompts |
| Workspace and units | Centered, bounded pasteboard work area, centimeters by default with exact printer-dot option, consistent dot-decimal UI formatting, stored printable values, centered rotations, stable anchor changes and text-axis/block resizing |
| Media | Embedded Zebra media catalog, user presets, continuous stock, corner radius, multi-across layouts, custom printer profiles with firmware version (`~HI` identification and firmware-gated warnings) and UTF-8 (`^CI28`) or Legacy CP850 (`^CI0` + `^FH_`) text encoding |
| Data | Configurable template markers, field catalogs, function-signature completion, preview samples, counters (`^SN`) and date/time sources (`^FC` or PC clock) |
| Viewer and import | Offline live preview, selected-label sizing, multiple `^XA` blocks, classified diagnostics with clickable line navigation, ZPL command hover explanations, local TCP 9100 Virtual Zebra printer capture, offline two-label 3-color overlay and ZPL diff, one-click Edit in Designer, embedded graphic import and magnified recalls |
| Output | TCP 9100 with status (`~HS`) and identity (`~HI`) readback, Windows RAW spooler, print job settings, label ZPL, exact print-job ZPL, PNG and exact-size PDF |
| App and packaging | `.lfl` files and association, recent files, theme-aware crash recovery, local rotating crash logs (`Help > Copy Diagnostic Info`, `Help > Open Logs Folder`), light/dark themes, Help > About, Help > Check for Updates, automated `.github/workflows/release.yml` and self-contained win-x64 Velopack packaging |

See the [README](../README.md) for the feature reference and [CHANGELOG.md](../CHANGELOG.md)
for user-visible changes since `v0.3.0`.

## Verification

The [CI run for `a774020`](https://github.com/HenriqueRicieri/LabelForge/actions/runs/40226945300)
passed all nine jobs with warnings treated as errors:

- Unit and fixture tests (public synthetic fixtures in CI; local runs also include an optional private corpus).
- Headless Avalonia E2E harness across light and dark designer passes, workspace layout, transform gestures, centimeter units, canvas display and viewer checks.
- Isolated `LabelForge.NativeQA --self-check` bootstrap/storage checks.
- Paint allocation check under the 70 KB per-frame budget (measured at 6,360 bytes per frame locally and in CI after ruler layout caching).

Risk-based native Windows checks on Windows 11 (build 26200) covered measured 1.0x, 1.25x
and 1.5x display scaling across light/dark broad and compact layouts, high-scale editing,
ruler guide gestures, save/reopen and exports. Full native/package evidence and checksums
live in the [validation record](RELEASE-VALIDATION.md).

## Git and distribution

- Default branch `main`; tags `v0.2.0`, `v0.3.0`, `v0.5.0`, `v0.6.0`, `v0.7.0`, `v0.8.0` and `v0.9.0` exist. Automated Windows releases publish `Setup.exe`, `Portable.zip`, Velopack feed files and `SHA256SUMS.txt` on GitHub Releases via `.github/workflows/release.yml`.
- `scripts/pack-windows.ps1` builds self-contained win-x64 Velopack packages pinned to the .NET 10.0.13 runtime (including companion `LabelForge.Mcp.exe`), with runtime/font/native notice verification before packing.
- User data lives in `%LocalAppData%/LabelForge.UserData`, outside the installation directory.
- The latest local unsigned `0.4.0` candidate from `a774020` passed archive/notice verification, an in-place Setup repair over the previous local install, a byte comparison of all 264 installed files and an installed-app smoke test (`.lfl` association launch, ZPL export, Save As, offline viewer, clean close).

## Known limits

- **English only:** UI strings are inline in code and views; `.resx` extraction is deferred.
- **Windows-first:** Linux and macOS behavior and packaging are unvalidated.
- **No physical printer validation:** Real printer and barcode-scanner checks are outside the current plan because hardware is unavailable locally. Network sends confirm byte delivery, not physical output.
- **Renderer and font limits:** Font 0 uses a pinned preview substitute (Roboto Condensed). Bitmap fonts B/E/F/G/H and some `^FB`/`^FR`/`^PM` behaviors have known BinaryKits preview limitations documented in the UI. Auto character width is an estimate; the printer chooses its default when width is omitted.
- **Partial ZPL import:** Import covers the supported document model. Downloaded fonts, stored formats (`^DF`/`^XF`) and resources held only in printer memory cannot be recovered from a source file.
- **Pre-distribution release gates:** Clean-profile Windows installation, uninstall/reinstall of the final package, and exact Rust compiler/standard-library provenance for Velopack's x86 native helpers remain deferred until external distribution is planned.

See [Roadmap](ROADMAP.md) for upcoming work and completion criteria.
