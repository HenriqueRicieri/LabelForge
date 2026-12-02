# Project status

Updated 2026-12-02. Latest `main` commit before milestone planning: `5670dde`;
verified installed release candidate code baseline:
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
| Workflow | Start screen, labeled creation rail with grouped 2D codes, place-and-type, repeat placement, Elements search, quick content editing, F2, previous/next field navigation and unsaved-changes prompts |
| Workspace and units | Centered, bounded pasteboard work area, centimeters by default with exact printer-dot option, stored printable values, centered rotations, stable anchor changes and text-axis/block resizing |
| Media | Embedded Zebra media catalog, user presets, continuous stock, corner radius, multi-across layouts and printer profiles |
| Data | Configurable template markers, field catalogs, function-signature completion, preview samples, counters (`^SN`) and date/time sources (`^FC` or PC clock) |
| Viewer and import | Offline live preview, selected-label sizing, multiple `^XA` blocks, diagnostics, embedded graphic import and magnified recalls |
| Output | TCP 9100 with status readback (`~HS`), Windows RAW spooler, print job settings, label ZPL, exact print-job ZPL, PNG and exact-size PDF |
| App and packaging | `.lfl` files and association, recent files, theme-aware crash recovery, light/dark themes, Help > About, Help > Check for Updates and self-contained win-x64 Velopack packaging |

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

- Default branch `main`; tags `v0.2.0` and `v0.3.0` exist. Target candidate version is `0.4.0`.
- No GitHub release has been published yet.
- `scripts/pack-windows.ps1` builds self-contained win-x64 Velopack packages pinned to the .NET 10.0.13 runtime, with runtime/font/native notice verification before packing.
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
