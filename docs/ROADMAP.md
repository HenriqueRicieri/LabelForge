# Roadmap

Updated 2026-12-02 against verified baseline
[`a774020`](https://github.com/HenriqueRicieri/LabelForge/commit/a77402064a824c0f1a15ef56c08deb0debbdde99).

The original M0-M5 designer, viewer, printing, export and usability milestones are
implemented. The local unsigned `0.4.0` candidate from `a774020` is installed and
sufficient for internal use; no public release has been published yet.

Scope decisions already taken:
- Physical printer and barcode-scanner validation (G9) is outside the active release plan because hardware is unavailable locally; software transport/status tests continue using fake printers.
- Legacy `0.3.0`-to-`0.4.0` upgrade testing was removed from the release gates because there are no active external users to migrate.

## Completed release-prep milestones

- **Risk-based native Windows validation (G8, done 2026-09-29):** measured 100%, 125% and 150% scaling across 12 theme/window layouts plus targeted high-scale editing, guide gestures, save/reopen and export checks. See [validation record](RELEASE-VALIDATION.md).
- **Paint allocation and warnings (G10, done 2026-09-26):** ruler `TextLayout` caching reduced frame allocation from ~74 KB to 6,360 bytes in both themes under the unchanged 70 KB budget; platform warnings resolved and CI runs with warnings as errors.

## Planned feature work

Ordered by practical value for designing, debugging and validating Zebra labels.

### 1. Legacy firmware encoding and printer firmware profiles [P1]

- **Legacy CP850 text encoding:** the generator currently emits `^CI28` (UTF-8), which requires Zebra firmware `x.14+`. Add a Legacy 850 mode emitting `^CI0` and `^FH_` hex escapes for non-ASCII literals while keeping template markers verbatim and warning on unencodable characters.
- **Firmware profiles and checks:** extend `PrinterProfile` with firmware version (auto-detected via `~HI` over TCP 9100 or entered manually for Windows queues) and add a manual-cited rule table that warns when a label uses commands gated by newer firmware (`^CI28+`, `^BX` aspect ratio/escape defaults, `^FO`/`^FT` justification, etc.).

### 2. Virtual printer and label comparison [P1-P2]

- **Virtual printer in the viewer:** listen on TCP 9100 (loopback by default, LAN opt-in), answer `~HS` and `~HI` so print clients do not stall, keep raw received bytes locally in a capped capture list, render offline and allow opening, importing or saving captured jobs. Document how to point a Windows RAW queue at `127.0.0.1:9100`.
- **Compare two labels:** compare two files or captures offline with side-by-side and three-color overlay views, pixel-diff counts, whitespace-insensitive ZPL diff, and best-effort marker-to-value comparison between a template and a filled capture.

### 3. 2D GS1 standards and barcode catalog updates [P1-P2]

- **GS1 DataMatrix [P1]:** reuse `Gs1Payload` and `Gs1Catalog` on Data Matrix (`^BX`) with explicit FNC1 escape declaration (`g` parameter), panel toggle and import round-trip.
- **GS1 Digital Link QR [P1]:** builder and read-back on QR elements producing validated `https://id.gs1.org/...` URIs (primary key ordering, GTIN check digits, editable domain).
- **Rectangular Data Matrix [P2]:** add Square / Rectangular (`^BX` parameter `a`) with classic ECC 200 footprint math and firmware note; check DMRE support if hardware becomes available.
- **Generated GS1 AI catalog [P2]:** generate `Gs1Catalog` from GS1's published syntax dictionary via a script under `scripts/`, recording the specification version and adding date/pair validation rules.

### 4. Command-line printing and batch jobs [P2]

- Add headless CLI entry points (`print` and `export`) accepting `.lfl` or `.zpl`, target printer (`tcp:host[:port]` or Windows queue), copy count and optional CSV data files.
- Validate every CSV row (barcode data, GS1 rules, lengths) before sending or writing output, with clear per-row error reports and script-friendly exit codes.

### 5. Quality-of-life improvements [P3]

- **Startup update check:** silent, at-most-daily background check once a GitHub Release is published.
- **Draft marking for test prints:** optional per-job "Test print" stamp added only to that print run, never to saved or exported ZPL.
- **HIBC builder:** concatenated primary/secondary builder and validator with Mod 43 check character.
- **Local print log:** size-capped local history of sent jobs (timestamp, document, target, copies, byte hash) with open/reprint actions.

### 6. External Windows release (`v0.4.0`, in progress)

The installed unsigned `0.4.0` candidate from `a774020` covers internal use (repair, 264-file match, `.lfl` association, export, viewer and clean-close checks passed). Before publishing an installer externally on GitHub Releases:

- Smoke-test the release package on a clean Windows user profile.
- Run a full uninstall/reinstall cycle on the final candidate.
- Assess the remaining Rust compiler/standard-library provenance gap for Velopack's x86 native helpers (documented in [validation record](RELEASE-VALIDATION.md)).
- Finalize [0.4.0 release notes](RELEASE-NOTES-0.4.0-DRAFT.md) and tag the release.

## Later, when a workflow requires it

| Work | Decision | Trigger to revisit |
| --- | --- | --- |
| Localization (F5) | Deferred; English-only UI | Target audience/language and resources to extract and maintain strings |
| More ZPL import coverage | Supported-model import works; full ZPL coverage out of scope | Representative input loses a needed command or resource |
| Variable input rules (C2) | Deferred; no per-variable operator prompt | Standalone printing needs pick lists, masks or required values |
| Stored formats `^DF`/`^XF` (D2) | Deferred; direct jobs and downstream filling work | Measured batch-transfer cost or a required printer-memory workflow |
| Font audit (D3) | Deferred; supported fonts are universal (`0` and `A`-`H`) | Downloaded or optional fonts enter the model |
| Downscaled underlay cache (H8) | Measured and deferred (0.05-0.37 ms median saving) | Native workloads show a real bottleneck |
| RFID encoding (`^RS`/`^RF`, I8) | Deferred; import warns on RFID commands | RFID printer/media available and a concrete use case |
| Cross-platform support | Planned, unvalidated | Windows release baseline established and target OS validation/packaging funded |

Prioritize a reproduced editing/printing problem or a documented operator workflow before
adding features to match another label editor.

## Record completion

For each completed item, record the commit, relevant regression results and remaining
limits. Update [status](STATUS.md), [changelog](../CHANGELOG.md) and this roadmap when
their conclusions change. Do not close work from CI alone when acceptance requires native
UI or an installer check.
