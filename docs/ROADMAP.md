# Roadmap

Updated 2026-12-02 against `main` (`5670dde`; latest verified release candidate code baseline
[`a774020`](https://github.com/HenriqueRicieri/LabelForge/commit/a77402064a824c0f1a15ef56c08deb0debbdde99)).

The original M0-M5 designer, viewer, printing, export and usability milestones are
implemented. The local unsigned `0.4.0` candidate from `a774020` is installed and
used internally; no public GitHub release has been published yet.

Scope decisions already taken:
- Physical printer and barcode-scanner validation is outside the active release plan because hardware is unavailable locally; software transport/status tests continue using fake printers, supplemented by an offline bitmap decode check planned for `0.6.0`.
- Legacy `0.3.0`-to-`0.4.0` upgrade testing was removed from the release gates because there are no active external users to migrate.

## Completed release-prep milestones

- **Risk-based native Windows validation (done 2026-09-29):** measured 100%, 125% and 150% scaling across 12 theme/window layouts plus targeted high-scale editing, guide gestures, save/reopen and export checks. See [validation record](RELEASE-VALIDATION.md).
- **Paint allocation and warnings (done 2026-09-26):** ruler `TextLayout` caching reduced frame allocation from ~74 KB to 6,360 bytes in both themes under the unchanged 70 KB budget; platform warnings resolved and CI runs with warnings as errors.

## Planned milestones

Ordered by practical value for designing, debugging, validating and shipping Zebra labels.

### Milestone 1: `v0.4.0` (First-impression polish and public Windows release)

- **Viewer command classification:** separate ZPL commands handled by LabelForge (`^PW`, `^LL`, `^CI`, `^PQ`, `^MD`, `^PR`, `^MNN`) from preview-ignored printer controls and genuinely unsupported commands so clean labels stop showing false unsupported counts.
- **Consistent UI numeric formatting:** unify decimal separators across numeric inputs, canvas readouts, viewer dimensions and warnings while keeping ZPL and `.lfl` serialization strictly culture-invariant.
- **Selection handle visual clearance:** offset the drawn selection frame and handles slightly outside ink bounds so bottom handles do not obscure barcode interpretation digits.
- **Local crash logs and diagnostics:** rotating crash logs under `%LocalAppData%/LabelForge.UserData/logs` (no label content), plus `Help > Open Logs Folder` and `Help > Copy Diagnostic Info`.
- **Automated release workflow and public `v0.4.0` tag:** add `.github/workflows/release.yml` for `v*` tags (`Setup.exe`, `Portable.zip`, `SHA256SUMS.txt` and notice guards), run clean-profile and uninstall/reinstall smoke checks, document Velopack's supplemental Rust helper notices as an accepted limitation, refresh README screenshots and publish `v0.4.0` on GitHub Releases.

### Milestone 2: `v0.5.0` (Production reliability, firmware profiles and debugging)

- **Core validation engine and unified Preflight panel:** move design-time and raw-ZPL checks into `LabelForge.Core` (`Error` / `Warning` / `Info` findings, including small-text and edge-proximity checks) and surface them in a clickable Preflight panel that selects and focuses affected elements.
- **Legacy CP850 text encoding:** add a Legacy 850 mode emitting `^CI0` and `^FH_` hex escapes for non-ASCII literals while keeping template markers verbatim and reporting unencodable characters.
- **Printer firmware profiles and checks:** extend `PrinterProfile` with firmware version (auto-detected via `~HI` over TCP 9100 or entered manually for Windows queues) and add a ZPL-manual-cited rule table warning on firmware-gated commands (`^CI28+`, `^BX` aspect ratio/escape defaults, `^FO`/`^FT` justification, etc.). Show active printer profile and encoding in the Designer setup bar.
- **Virtual printer in the viewer:** listen on TCP 9100 (loopback by default, LAN opt-in), answer `~HS` and `~HI`, keep raw received bytes locally in a capped capture list, render offline and allow opening, importing or saving captured jobs. Document how to point a Windows RAW queue at `127.0.0.1:9100`.
- **Compare two labels:** compare two files or captures offline with side-by-side and three-color overlay views, pixel-diff counts, whitespace-insensitive ZPL diff, and best-effort marker-to-value comparison between a template and a filled capture.
- **Designer-to-Viewer workflow polish:** one-click `Open in ZPL Viewer` and `Import into Designer`, ZPL line highlighting for selected elements, clickable Viewer diagnostics jumping to source lines, deterministic ZPL command hover explanations, and a compact quick-action strip in the Designer.

### Milestone 3: `v0.6.0` (2D GS1 Sunrise 2027, barcode decode QA and batch CLI)

- **GS1 DataMatrix:** reuse `Gs1Payload` and `Gs1Catalog` on Data Matrix (`^BX`) with explicit FNC1 escape declaration (`g` parameter), panel toggle and import round-trip.
- **GS1 Digital Link QR:** builder and read-back on QR elements producing validated `https://id.gs1.org/...` URIs (primary key ordering, GTIN check digits, editable domain).
- **Generated GS1 AI catalog and rectangular Data Matrix:** generate `Gs1Catalog` from GS1's published syntax dictionary via `scripts/` (recording specification version and date/pair rules) and add Square / Rectangular (`^BX` parameter `a`) with classic ECC 200 footprint math.
- **Offline barcode decode check:** verify rendered label bitmaps with an offline decoder (`ZXing.Net` + SkiaSharp) to catch clipping or overlap and display the exact decoded payload (including GS1 FNC1/GS separators and Digital Link URLs).
- **Headless CLI and Designer CSV record preview:** shared Core CSV validation engine powering `LabelForge.exe print` / `export` with script-friendly exit codes, plus a Designer record browser and named test-data scenarios (`Record 1 / N` and `Check all rows`).
- **Operational polish:** silent daily startup update check (once `v0.4.0` is published), per-job `Test print` draft stamp, size-capped local print log with open/reprint, and a quick `Grid / Table` (`^GB`) layout helper.

### Milestone 4: `v0.7.0` (Headless MCP server and deterministic evals)

- **Machine schema and atomic document operations:** JSON Schema for `.lfl` documents and all-or-nothing validated edit operations in `LabelForge.Core`.
- **Offline MCP server (`LabelForge.Mcp`):** stdio server wrapping the shared Core renderer, checks, importer and generator with no network calls or API keys required, shipped alongside the app and standalone.
- **Deterministic eval harness:** C# evaluation suite grading synthetic and adversarial label tasks against `LabelForge.Core` checks and geometry.

### Milestone 5: `v0.8.0+` (Renderer independence, code signing and optional extensions)

- **Renderer independence behind `IZplRenderer`:** evaluate removing the transitive `SixLabors.ImageSharp` dependency (clearing the six suppressed CVEs in `Directory.Build.props` and improving `^FR`/`^FB`/2D preview fidelity).
- **Windows code signing:** apply the open-source repository to SignPath Foundation to sign release binaries and installers and eliminate Windows SmartScreen prompts.
- **Optional live bridge and assistant tooling:** local named-pipe bridge into the running Designer (with single-step undo), photo-to-label reconstruction aids, and an opt-in provider-agnostic assistant panel if user demand warrants it.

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
