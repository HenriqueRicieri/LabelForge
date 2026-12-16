# Roadmap

Updated 2026-12-07 against `main` (latest published GitHub Release: `v0.10.0`).

Milestones 1 through 5 are implemented and published on GitHub Releases (`v0.5.0`, `v0.6.0`,
`v0.7.0`, `v0.8.0`, `v0.9.0` and `v0.10.0`), including automated Windows packaging via Velopack and the
companion `LabelForge.Mcp.exe` offline MCP server.

Scope decisions already taken:
- Physical printer and barcode-scanner validation is outside the active release plan because hardware is unavailable locally; software transport/status tests continue using fake printers, supplemented by the offline bitmap decode check (`ZXing.Net` + SkiaSharp) shipped in `v0.6.0`.
- Legacy `0.3.0`-to-`0.4.0` upgrade testing was removed from the release gates because there are no active external users to migrate.

## Experimental Designer

The split workspace on `main` remembers panel preferences. Both layouts now link
multi-selection across Elements, Properties and generated ZPL. Both use the same
property editors for all ten element types. Guide snapping and distribution
have been verified with rotated text and mixed ZPL anchors. Data now identifies
the active preview file and record. Preflight opens the affected properties
and keeps the selection and zoom after a repair. Rapid edits invalidate older preview
results. PNG and PDF exports retain their original data and dimensions.
Designer and Viewer now check for unsaved work before closing or replacing a
document. Next, verify encoding recovery and conversion when opening a
separate Viewer copy of a legacy file.
Native mixed-DPI testing remains open before wider rollout.

## Completed release-prep milestones

- **Risk-based native Windows validation (done 2026-09-29):** measured 100%, 125% and 150% scaling across 12 theme/window layouts plus targeted high-scale editing, guide gestures, save/reopen and export checks. See [validation record](RELEASE-VALIDATION.md).
- **Paint allocation and warnings (done 2026-09-26):** ruler `TextLayout` caching reduced frame allocation from ~74 KB to 6,360 bytes in both themes under the unchanged 70 KB budget; platform warnings resolved and CI runs with warnings as errors.

## Shipped milestones

Ordered chronologically as implemented and published on GitHub Releases.

### Milestone 1: `v0.4.0` / `v0.5.0` baseline (First-impression polish and automated releases, shipped)

- **Viewer command classification (done):** separate ZPL commands handled by LabelForge (`^PW`, `^LL`, `^CI`, `^LH`) from non-visual printer controls (`^PQ`, `^MD`, `^PR`, `^MM`, `^MN`, `^CO`, `^ID`, `~JB`) and genuinely unsupported commands so clean labels stop showing false unsupported counts.
- **Consistent UI numeric formatting (done):** unify decimal separators across numeric inputs, canvas readouts, viewer dimensions and warnings while keeping ZPL and `.lfl` serialization strictly culture-invariant.
- **Selection handle visual clearance (done):** offset the drawn selection frame and handles slightly outside ink bounds so bottom handles do not obscure barcode interpretation digits.
- **Local crash logs and diagnostics (done):** rotating crash logs under `%LocalAppData%/LabelForge.UserData/logs` (no label content), plus `Help > Open Logs Folder` and `Help > Copy Diagnostic Info`.
- **Automated release workflow (done):** `.github/workflows/release.yml` for `v*` tags producing `Setup.exe`, `Portable.zip`, Velopack feed files, `SHA256SUMS.txt` and notice verification on GitHub Releases.

### Milestone 2: `v0.5.0` (Production reliability, firmware profiles and debugging, implemented on `main`)

- **Core validation engine and unified Preflight panel (done):** design-time and raw-ZPL checks in `LabelForge.Core` (`Error` / `Warning` / `Info` findings, including small-text and edge-proximity checks) surfaced in a clickable Preflight panel that selects and focuses affected elements.
- **Legacy CP850 text encoding (done):** Legacy 850 mode emitting `^CI0` and `^FH_` hex escapes for non-ASCII literals while keeping template markers verbatim and reporting unencodable characters.
- **Printer firmware profiles and checks (done):** `PrinterProfile` firmware versions (auto-detected via `~HI` over TCP 9100 or entered manually for Windows queues) and a ZPL-manual-cited rule table warning on firmware-gated commands, with active printer profile and encoding shown in the Designer setup bar.
- **Virtual printer in the viewer (done):** TCP 9100 listener (loopback by default, LAN opt-in) answering `~HS` and `~HI`, keeping raw received bytes locally in a capped capture list, rendering offline and allowing open, import or save of captured jobs.
- **Compare two labels (done):** compare two files or captures offline with side-by-side and three-color overlay views, pixel-diff counts, whitespace-insensitive ZPL diff, and best-effort marker-to-value comparison between a template and a filled capture.
- **Designer-to-Viewer workflow polish (done):** one-click `Open in Viewer` and `Edit in Designer`, ZPL line highlighting for selected elements, clickable Viewer diagnostics jumping to source lines, deterministic ZPL command hover explanations, and a compact quick-action strip in the Designer.

### Milestone 3: `v0.6.0` (2D GS1 Sunrise 2027, barcode decode QA and batch CLI, implemented on `main`)

- **GS1 DataMatrix (done):** reuse `Gs1Payload` and `Gs1Catalog` on Data Matrix (`^BX`) with explicit FNC1 escape declaration (`g` parameter), panel toggle and import round-trip.
- **GS1 Digital Link QR (done):** builder and read-back on QR elements producing validated `https://id.gs1.org/...` URIs (primary key ordering, GTIN check digits, editable domain).
- **Generated GS1 AI catalog and rectangular Data Matrix (done):** generate `Gs1Catalog` from GS1's published syntax dictionary via `scripts/` (recording specification version and date/pair rules) and add Square / Rectangular (`^BX` parameter `a`) with classic ECC 200 footprint math.
- **Offline barcode decode check (done):** verify rendered label bitmaps with an offline decoder (`ZXing.Net` + SkiaSharp) to catch clipping or overlap and display the exact decoded payload (including GS1 FNC1/GS separators and Digital Link URLs).
- **Headless CLI and Designer CSV record preview (done):** shared Core CSV validation engine powering `LabelForge.App print` / `export` with script-friendly exit codes, plus a Designer record browser and named test-data scenarios (`Record 1 / N` and `Check all rows`).
- **Operational polish (done):** silent daily startup update check, per-job `Test print` draft stamp, size-capped local print log with open/reprint, and a quick `Grid / Table` (`^GB`) layout helper.

### Milestone 4: `v0.7.0` (Headless MCP server and deterministic evals, implemented on `main`)

- **Machine schema and atomic document operations (done):** JSON Schema for `.lfl` documents (`LabelSchema`) and all-or-nothing validated edit operations (`DocumentOps`) in `LabelForge.Core`.
- **Offline MCP server (`LabelForge.Mcp`) (done):** stdio server (`src/LabelForge.Ai` + `src/LabelForge.Mcp`) wrapping the shared Core renderer, checks, importer, generator, CSV batch validation, and offline barcode decode check with no network calls or API keys required, plus `Help > Connect an AI assistant...` in the desktop app.
- **Deterministic eval harness (done):** C# evaluation suite (`tools/LabelForge.Evals`) grading 20 synthetic and adversarial label tasks against `LabelForge.Core` checks and geometry, with baseline results in [docs/evals/README.md](evals/README.md).

### Milestone 5: `v0.8.0` / `v0.9.0` / `v0.10.0` (Renderer independence, live AI, in-app assistant, ZPL Viewer workflow and provenance)

- **Renderer independence behind `IZplRenderer` (done):** replaced the transitive `BinaryKits.Zpl.*` / `SixLabors.ImageSharp` NuGet packages with an internal MIT-derived SkiaSharp-backed engine (`src/LabelForge.ZplEngine`), removing `SixLabors.ImageSharp` and all six NuGet audit suppressions in `Directory.Build.props` (see [ADR 0001](adr/0001-renderer-independence.md)). Follow-up engine fidelity fixes cover white `^GE`/`^FR ^GE`, 1-dot `^GD`, rectangular `^BX` with full GS1 mid-payload FNC1, `^B2 e=Y`, `^FB` line cap and justification, comment-tolerant `^XA`/`^XZ` block boundaries, and bare `~` parameter preservation.
- **Windows code signing and release verification (`J12`, pipeline prepared; Authenticode signing deferred pending public adoption):** added `SECURITY.md`, `docs/CODE-SIGNING.md`, split `-SkipPack`/`-SkipPublish` support in `scripts/pack-windows.ps1`, GitHub Build Provenance Attestations (`actions/attest-build-provenance@v4`) on all release assets, and opt-in SignPath signing + Authenticode verification hooks in `.github/workflows/release.yml`. SignPath Foundation declined the initial application on 2026-12-07 due to early-stage public visibility and invited reapplication once broader community adoption is established.
- **Live AI bridge (done):** current-user-only named-pipe host in Designer (`Tools > Allow AI control`, clickable `AI connected` status badge, single-step undo on `apply_ops`, gesture-busy and document-epoch guards), `LabelForge.Mcp --attach` with 8 live tools alongside the 15 headless tools, and the `ai-bridge` E2E scenario in CI.
- **Photo-to-label reconstruction (`AI30`, done):** `PhotoLabelComparison` in Core (EXIF uprighting, normalized crop, projection-variance auto-deskew, Sauvola adaptive thresholding for uneven lighting, `RenderComparison` ink-box edge diff, side-by-side + 50% blend overlay PNGs, and offline ZXing multi-barcode decoding), exposed via `compare_with_image` and the `photo-to-label` MCP prompt (with dithered `ImageElement` fallback), verified across 5 synthetic degraded-photo evals (25/25 total).
- **Opt-in in-app assistant (`AI20`-`AI21`, done):** provider-agnostic `IAiChatClient` (Anthropic with prompt caching + OpenAI-compatible) behind an opt-in **Assistant** inspector tab, Windows DPAPI encrypted API key store, live payload disclosure with sample values redacted by default, before/after thumbnail proposals applied in 1 undo step, and offline fake-client unit + E2E (`ai-assistant`) coverage in CI.

### Toward `v1.0.0`

- **Windows distribution and code signing (`J12`):** publish through trusted distribution channels (such as WinGet and/or Microsoft Store MSIX, where Microsoft signs Store packages at no cost) and reapply to SignPath Foundation once LabelForge gains broader public adoption so direct GitHub Release `.exe` assets also ship with Authenticode signatures.
- **Final Windows installer verification:** clean-profile Windows installation and uninstall/reinstall smoke pass on the `v1.0.0` release candidate.
- **Engine and UX polish:** continue closing real-world ZPL rendering/import edge cases and desktop rough edges surfaced during day-to-day template work.

## Later, when a workflow requires it

| Work | Decision | Trigger to revisit |
| --- | --- | --- |
| Localization | Deferred; English-only UI | Target audience/language and resources to extract and maintain strings |
| More ZPL import coverage | Supported-model import works; full ZPL coverage out of scope | Representative input loses a needed command or resource |
| Variable input rules | Deferred; no per-variable operator prompt | Standalone printing needs pick lists, masks or required values |
| Stored formats `^DF`/`^XF` | Deferred; direct jobs and downstream filling work | Measured batch-transfer cost or a required printer-memory workflow |
| Font audit | Deferred; supported fonts are universal (`0` and `A`-`H`) | Downloaded or optional fonts enter the model |
| Downscaled underlay cache | Measured and deferred (0.05-0.37 ms median saving) | Native workloads show a real bottleneck |
| RFID encoding (`^RS`/`^RF`) | Deferred; import warns on RFID commands | RFID printer/media available and a concrete use case |
| HIBC builder | Deferred; healthcare-specific data format | Concrete healthcare label workflow requires HIBC |
| Autonomous AI printing | Deferred; printing remains an explicit human action | Concrete guarded operator workflow |
| Cross-platform support | Planned, unvalidated | Windows release baseline established and target OS validation/packaging funded |

Prioritize a reproduced editing/printing problem or a documented operator workflow before
adding features to match another label editor.

## Record completion

For each completed item, record the commit, relevant regression results and remaining
limits. Update [status](STATUS.md), [changelog](../CHANGELOG.md) and this roadmap when
their conclusions change. Do not close work from CI alone when acceptance requires native
UI or an installer check.
