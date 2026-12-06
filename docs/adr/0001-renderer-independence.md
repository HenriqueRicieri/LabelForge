# ADR 0001: Renderer independence and removal of SixLabors.ImageSharp

- **Date:** 2026-12-06
- **Status:** Accepted and implemented
- **Scope:** `IZplRenderer`, `src/LabelForge.ZplEngine`, `src/LabelForge.Core`

## Context

LabelForge previously consumed `BinaryKits.Zpl.Viewer` 1.3.1 as a NuGet package, which pulled
`BinaryKits.Zpl.Label` 3.3.1 and transitively `SixLabors.ImageSharp` 3.1.12. That dependency
chain created three concrete problems:

1. **Security audit debt:** `SixLabors.ImageSharp` 3.1.12 carried six unpatched NuGet advisories
   (`GHSA-gwg2-r3hj-4w44`, `GHSA-j3p4-wp97-rph4`, `GHSA-j9gm-c75j-xc9q`, `GHSA-wmxv-xphr-5c9g`,
   `GHSA-jjfr-hcj7-qf5w`, `GHSA-v76p-62qx-wwq2`) that had to be suppressed individually in
   `Directory.Build.props`.
2. **Licensing and upgrade lock-in:** Fixes for those advisories exist only in ImageSharp 4.x,
   which requires a Six Labors commercial build key and uses a split license incompatible with
   unrestricted downstream or closed builds.
3. **Preview fidelity control:** All offline preview quirks (`^FR` behavior, `^FB` line wrapping,
   bitmap font sizing, QR vertical offset, `^BX` extensions) lived inside a precompiled third-party
   package.

Inspection of the upstream MIT-licensed source (`BinaryKits.Zpl` commit
`9d316458c33c90608859cc935d3ba1e0c7587be7`) showed that the rendering path used
`SixLabors.ImageSharp` in only one place: `ImageSharpImageConverter.ConvertImage(byte[], int)`,
called by `^GF` and `~DG` command analyzers to turn 1-bit GRF bytes into an RGBA PNG that
`GraphicFieldElementDrawer` and `RecallGraphicElementDrawer` immediately decoded back into an
`SKBitmap` with SkiaSharp. The other two ImageSharp references (`ZplDownloadGraphics` and
`ZplDownloadObjects`) were unused ZPL-writing helpers; LabelForge encodes graphics directly in
`LabelForge.Core/Imaging`.

## Options considered

### Option A: Internal SkiaSharp-backed engine derived from BinaryKits (MIT)

Vendor the MIT-licensed `BinaryKits.Zpl.Label` and `BinaryKits.Zpl.Viewer` sources at the exact
`9d316458c33c90608859cc935d3ba1e0c7587be7` baseline into an internal project
(`src/LabelForge.ZplEngine`) behind `IZplRenderer`, drop the unused ImageSharp download writers,
replace `ImageSharpImageConverter` with a direct SkiaSharp `SkiaSharpImageConverter`, dispose
decoded graphic `SKBitmap` instances, and retain the upstream MIT license notice.

- **Pros:** Removes `SixLabors.ImageSharp` and all six CVE suppressions immediately; preserves
  calibrated geometry and text metrics across 15+ barcode symbologies, ZPL text blocks, code pages
  and graphic commands; aligns runtime dependencies with Avalonia (`SkiaSharp` 3.119.4,
  `HarfBuzzSharp` 8.3.1.3, `SkiaSharp.HarfBuzz` 3.119.1, `ZXing.Net` 0.16.11); gives full local
  control over future preview fidelity fixes.
- **Cons:** Adds ~11k lines of internal C# code to maintain under `src/LabelForge.ZplEngine`.

### Option B: Greenfield native SkiaSharp ZPL renderer from scratch

Build a brand-new ZPL command analyzer and SkiaSharp drawer covering the model and corpus without
reusing BinaryKits code.

- **Pros:** Smaller initial surface area tailored strictly to LabelForge's model.
- **Cons:** High risk of pixel and geometry regressions across 15+ symbologies, rotated `^FO`/`^FT`
  origins, `^FB`/`^TB` wrapping, and real-world driver captures; requires recalibrating existing
  footprint and interpretation-line invariants while still depending on the exact same SkiaSharp,
  HarfBuzz and ZXing.Net libraries.

## Decision

Adopt **Option A**: create `src/LabelForge.ZplEngine` (MIT-attributed internal fork of
`BinaryKits.Zpl` commit `9d316458c33c90608859cc935d3ba1e0c7587be7`) with `SkiaSharpImageConverter`
and zero `SixLabors.ImageSharp` dependency, keeping `IZplRenderer` as the isolation boundary.

## Measured verification

Before swapping the engine, all 81 `^XA..^XZ` label blocks across 43 inputs (9 committed ZPL
fixtures, 29 real production templates from the local corpus, and 5 built-in starters) were
rendered to raw BGRA pixels (`58,593,395` total pixels) and compared pixel-by-pixel against the
new `LabelForge.ZplEngine` output:

| Metric | Baseline (BinaryKits 1.3.1 + ImageSharp) | New (`LabelForge.ZplEngine` + SkiaSharp) |
| --- | --- | --- |
| Total label blocks compared | 81 | 81 |
| Pixel-identical blocks | 81 / 81 | 79 / 81 (all 29 corpus templates and all 5 starters: 100% identical) |
| Differing pixels | 0 | 7 / 58,593,395 (0.000012%, max channel delta 19/255 on antialiased glyph edges in 2 fixtures) |
| Diagnostic diffs (errors / unknown commands) | 0 | 0 |
| Total render time (81 blocks) | 3,618 ms | 2,708 ms (-25.1%) |
| `SixLabors.ImageSharp` references | 1 transitive (`3.1.12`) | 0 |
| `NuGetAuditSuppress` entries | 6 (`Directory.Build.props`) | 0 (`Directory.Build.props` removed) |

The 25.1% speedup comes from replacing `ImageSharpImageConverter`'s per-row `BitArray` and LINQ
`Skip`/`Take` allocations with direct SkiaSharp pixel writes on `^GF` and `~DG` graphics.

## Consequences

- `Directory.Build.props` and all six NuGet audit suppressions are deleted; `dotnet restore -warnaserror`
  and `dotnet build -c Release -warnaserror` pass cleanly with zero suppressed advisories.
- `SixLabors.ImageSharp` is removed from `LabelForge.App` and `LabelForge.Mcp` publish outputs and
  from `THIRD-PARTY-NOTICES.md` and `licenses/manifest.json`.
- `LabelForge.Tests` enforces with a unit test that neither `LabelForge.Core` nor
  `LabelForge.ZplEngine` references `SixLabors.ImageSharp`.
- Future preview fidelity improvements (`^FR`, `^FB`, bitmap fonts, QR offset, `^BX` extensions)
  can be made directly and incrementally inside `src/LabelForge.ZplEngine` with unit and pixel
  regression tests.
