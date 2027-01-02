# Changelog

User-visible changes on `main` since `v0.3.0`, updated through 2027-01-02.

## Unreleased

### Read-only label library

- **File > Label library** in the Designer scans nested folders offline.
  Search `.lfl`, `.zpl` and `.prn` files by path, text, field name, marker,
  ZPL or issue code. Broken files appear alongside usable previews.
- **Rescan** compares findings by file, record and format. A new issue
  stays visible even if the total falls. Matching CSV files are optional.
  Captured `.prn` jobs keep their literal values.

### Offline comparison

- The Viewer compares the selected CSV record and previews the selected
  format. Its first difference across the job links to the original command
  when possible. It distinguishes a change in data, position, encoding,
  structure or another command. Captures and `.prn` files keep literal values.
- Changing the source or record discards outdated comparisons. The overlay
  and side-by-side views fit above the diagnosis. Detailed commands and
  tentative marker matches are available under **Commands and values**.

### Viewer preview

- Unsaved ZPL in the Viewer now survives a crash or a Windows sign-out. The next
  start offers it above the tabs and asks before replacing newer edits. A file
  that changed in the meantime is not overwritten without a question.
- A ZPL whose last `^XA` has no `^XZ` now shows an error that points to that
  line. It used to show an empty preview with the "No errors" status. The
  library and assistant checks report it too.
- The Viewer preview updates faster, most of all at 600 dpi, because it no longer
  encodes and decodes a PNG for the screen. Exports are unchanged.
- Editing during a slow preview no longer starts several renders in parallel.
  The Viewer finishes the running one, then draws only the latest edit.
- Automatic size now follows the label on screen when the file also stores a
  format with `^DF`. The stored format was counted as a label, so the next one
  lost its size or took another's. Library and assistant checks had the same
  mismatch.

### Designer

- Added **Find** (Ctrl+F) for field names and content. Step through matches
  in either direction and adjust coordinates and scalable font height in
  place. In narrow split windows, closing the source during a search gives
  the outline's space to the canvas. Closing search restores the layout.
- At 300 and 600 dpi, fields in the OCR fonts (E and H) are measured with the
  size the printer uses there. Selection, alignment, edge checks and assistant
  edits took them for narrower than they print.
- Editing a property now updates the selection readout immediately. The
  readout and position controls use the same centimeter rounding.

### Editing with an assistant

- When a live MCP client reads or edits the open label without asking for an image,
  the Designer no longer encodes one. At 600 dpi that kept the window busy for about
  0.3 s per call.
- Live MCP clients must pass the current `epoch` to `apply_ops`. Read it from
  `get_open_label` or the last successful edit. Undo, redo and edits to the
  same file invalidate older proposals, including delayed assistant replies.
- An optional `idempotency_key` identifies one reviewed edit. An identical
  retry can return the original result with `replayed: true`. Reusing that
  key with changed arguments now returns `idempotency_conflict`.
- `open_file` protects unsaved work. Operation batches reject edits to held
  groups and updates to unknown or read-only properties.
- The [technician trial](docs/evals/TECHNICIAN-TRIAL.md) prepares four
  synthetic troubleshooting cases and verifies saved copies offline.

### Windows distribution

- Added the original Rust notices for `compiler_builtins`, `core_arch` and
  `core_simd` to the Windows package. The [native inventory](licenses/native-manifest.json)
  now records the compiler and library revision for the Velopack 1.2.0 helpers.

### File protection

- Editing preferences in different windows now preserves unrelated fields.
  Media, printer profiles, field catalogs, recent files and local keys
  keep unreadable data intact instead of replacing it with an empty list.
- App and CLI coordinate history writes. A history error after a send is
  reported separately. Virtual printer capture cleanup only removes indexed
  jobs, and a truncated capture is skipped.
- The virtual printer marks a captured job as incomplete when the connection
  drops, listening stops early or the job exceeds the 20 MB limit. The warning
  stays with the saved capture and is shown when it opens in the Viewer.
- CLI export rejects an `--output` that points to the project, ZPL source
  or CSV, including hard links on Windows. A failed or cancelled write
  leaves an existing local destination intact.
- Viewer checks the last opened or saved bytes before replacing a local
  file. Save a copy or reload if the file changed elsewhere. A conversion
  to UTF-8 or removal of a byte order mark requires a separate file.
- Designer and Viewer protect local input files across imports and tab
  changes. Saving or exporting one format cannot replace its original.
- Designer asks what to print when a version 1 project has an ambiguous
  Code 128 Mod 10 setting. Save the reviewed copy under a new name.
  CLI and MCP also require a reviewed copy before processing that label.
- Projects with a stored `^FH` indicator or an explicit Code 128 Mod 10
  request use [version 2](docs/STATUS.md#project-compatibility) to prevent
  older builds from silently changing the label. Other projects stay at
  version 1.
- Opening a project rejects non-positive schema versions, invalid label
  dimensions, duplicate element IDs and out-of-range symbology or image
  values. Values produced by importing foreign ZPL stay readable.
  Edit operations that would produce such a value are refused.
- Assistant settings and silent update check save failures are reported
  instead of being dropped. Startup migrates printer profiles, print
  history, captured virtual printer jobs, stored secrets and logs as well,
  and reports legacy files it could not move.
- CSV batches with images are much faster and use far less memory. The
  generated ZPL is unchanged.
- Recovery remembers which local inputs to protect after a restart and
  keeps the previous snapshot until the new session saves its own.
- `--migrate-user-data` returns exit code 1 when known settings or
  recovery snapshots remain in the legacy installation folder. It
  reports conflicts without overwriting either file.

### Interface languages

- Choose English, Brazilian Portuguese or Spanish under `View > Language`.

### Printing

- Viewer can now send the reviewed bytes directly to a Windows RAW queue.
  Choose a queue explicitly and check the data and total. Removing a queue
  never redirects the job. Cancel during the queue check to send nothing.
  If a write is interrupted, verify the printer before reviewing a retry.

- An interrupted TCP write or incomplete Windows RAW job now reports
  uncertain delivery in the app and history. CLI exits with `5` in this
  case. Check the printer before retrying.
- A network print now reads the printer status reply to its very end before
  closing. A reply split across packets could reset the connection and make
  the printer discard a job it had not read yet, while the app reported it
  as sent.
- A second send to the same address or queue is blocked while the first
  is running in the same process. Changing the history selection keeps
  the reprint button disabled until the current attempt finishes.
- CSV batches now require a column for each script call. In `--data` jobs,
  a missing result stops both print and export before any output. Designer
  row checks and MCP `fill_from_csv` report the same missing column. Template
  exports without CSV keep their markers.
- Generated CSV headers keep multi-argument calls in one column. A trailing
  `@SUBSTRING(2,4)` selects characters from the supplied value and stays out
  of the column name.
- A Designer test print fills the markers with the values on the canvas, from
  the samples or the selected CSV record. Ordinary Designer prints and saved
  ZPL templates keep the markers.
- Viewer clears the CSV when a new document opens unless you opt to reuse
  a compatible record. Missing columns block printing. Empty cells stay
  empty. Printing sample values requires confirmation for each send.
- Review the record, full ZPL, byte count, destination and total across
  all formats before sending. Editing the job or destination invalidates
  the review. Viewer and the CLI report unresolved quantities as unknown.
- Captures and jobs from history open read-only in Viewer. Save or resend
  the original bytes, or choose `Edit a copy` to use them as a template.
- Reprint sends the same bytes as the first time, even if the file changed
  since. Print history can also open what was sent in the Viewer. A date the
  printer writes itself (`^FC`) still shows the day of the reprint.
- Print history now keeps the sent ZPL by default, compressed, up to 20 MB. The
  oldest jobs go first. If you had already changed this setting, it stays.
- A Latin-1 file opened in Viewer or printed from the command line is sent, and
  saved, with its original bytes instead of being converted to UTF-8.
- Accents coming from a CSV are escaped for the code page the label declares.
- Viewer, Designer test prints and raw ZPL batches preserve literal CSV and
  sample text in `^FH` fields. A value such as `LOTE_41` can no longer turn
  into `LOTEA`, even when the underscore comes from the template and `41`
  comes from the record. Use plain text for values previously entered as
  hex escapes. Complete escapes in the template keep their meaning.

### Barcodes in existing labels

- Importing a Code 128 that asks the printer for an extra Mod 10 digit
  (`^BC...,Y`) keeps the request. It used to be dropped without a warning, which
  could change the number a scanner reads. Properties shows the option and says
  the preview cannot draw the digit.
- A PDF417 taller than it is wide is drawn upright in the preview. It used to come
  out on its side and scrambled, and could not be scanned from the screen.
- QR codes no longer offer rotation, because `^BQ` only prints upright. The outline
  of an imported QR code with a rotation letter now sits on the symbol, and the
  letter is still kept when the label is saved.
- The outline of a Data Matrix matches the printed symbol. Ordinary text could be up
  to two sizes off, and long data was measured far too small.
- The outline of a Code 39 is no longer wider than its bars at ratios such as 2.1
  and 2.5.

### Fonts and shapes in existing labels

- Importing a label that gives fonts A to H a height and no width keeps the width
  automatic. It used to be set to the smallest size, so the text came out narrower
  when printed or exported again.
- An empty QR code no longer stops a continuous label or an MCP request with an
  error when nothing was previewed yet.
- A box or line thicker than its own side is outlined and measured at the size it
  prints. On continuous media the label was cut short in the middle of it.
- A filled box with rounded corners stays a box on import. It used to become a line
  and lose its corners.

### Accents in existing labels

- Importing a label that states no `^CI` keeps the printer's code page 850
  (`^CI0` with `^FH_` escapes) instead of switching it to `^CI28`, which older
  firmware cannot read. Text that code page cannot hold still uses `^CI28`.
- Imported marker fields keep their `^FH` indicator, so values another system
  fills in as hex escapes still print as letters.
- Viewer reports accents typed directly in a field the printer reads in another
  code page, with the escape that fixes each one. The preview draws them
  correctly either way, so it used to say "No errors".

### Unsaved changes

- Designer checks the saved project bytes before replacing an open file.
  Save a copy or reload when the original has changed elsewhere.
- Updating checks both editors again if either changed during the download.
  A failed updater launch leaves recovery active. Only one window offers
  each recovery snapshot at a time.
- Viewer now marks edited ZPL in the title. Closing checks both tabs, and
  switching a document through print history, virtual captures or the other
  editor asks before replacing unsaved work.
- Opening or saving through a storage provider clears the previous local
  save path. Local ZPL saves and capture exports replace the destination
  only after the new file has been written.

### Viewer exports and preview

- PNG and PDF keep the selected format, record, size and density from the
  start of the export. Auto-size applies immediately, even if the preview
  is still loading. Resizing during export no longer changes the PDF page.
- A late image or error from an earlier edit cannot replace the current
  preview or its status.

### Designer UI

- Designer ignores late preview images and errors after a newer edit.
  PNG and PDF exports keep the selected CSV row, label size and density
  even if you change them while the export runs.

- Clicking a Preflight issue linked to a field opens its properties and zooms
  to the selection. Preflight now distinguishes empty, pending and failed
  previews from a successful check.
- Switching labels clears the Designer CSV unless you pin it in Data. The tab
  shows the active file and record. Variable rows distinguish CSV values,
  empty cells, sample values and missing samples.

- Horizontal and vertical distribution now require three movable items.
  A group counts once and stays fixed if any member is locked.

- Selecting another element now scrolls Properties back to its name in both
  layouts. Undoing an edit on the same element keeps your scroll position.

- Elements, Properties and Generated ZPL now follow the canvas selection in both
  layouts. Ctrl-click toggles a field or group, and Shift-click selects a range
  in Elements. Click a generated field or press Enter to follow it without
  changing the inspector tab. The primary field remains selected for copying.

- The experimental split Designer remembers stacking, inspector width and visibility,
  and the generated ZPL panel across sessions. Resizing keeps the Elements search
  focused and restores the preferred panel sizes when space permits.

- Kept the Elements list linked to restored fields after undo and redo. Selecting
  another field keeps its generated ZPL highlighted even when values repeat.

- Aligned all creation rail tools (`Text`, `Shapes`, `Line`, `Barcode`, `QR code`, `Image`) on a
  single vertical center axis with a balanced `SplitButton` template and subtle dropdown chevrons
  so split tools no longer shift left relative to single-action tools.

## 0.10.0 (2026-12-07)

### Offline ZPL engine and import fidelity

- Fixed `ZplAnalyzer` to recognize `^XA`/`^XZ` block boundaries even when followed by comments or
  template directives, and stopped splitting bare `~` parameters (such as `^BX` escape `g=~`) or
  `~` characters inside `^FD` field data into spurious unknown commands.
- Fixed `^FB` rendering in `FieldBlockElementDrawer` to enforce `MaxLineCount` (overwriting the
  last line as Zebra firmware does), justify non-final multi-word lines (`J`), preserve
  `UseDefaultPosition` X, and removed the obsolete Designer preview warning.
- Clamped `^BQ` mask values to ZPL's valid `0..7` range (default `7`) and disposed intermediate
  SkiaSharp and HarfBuzz objects across `FieldBlockElementDrawer`, `TextFieldElementDrawer`, and
  `ZplElementDrawer`.
- Fixed `ZplCommandReader` to skip stray consecutive carets (`^^FH`, `^FH^^FD`) instead of
  swallowing the following command, and updated `LabelExtent.MeasureMm` to cover element origins
  so bottom-edge `^FT` fields stay printable on import.
- Classified `^CO`, `^ID`, and `~JB` as non-visual printer controls and `^IS`/`^IL`/`^FC` as
  not-drawn-in-preview in `ZplCommandDiagnostics`, and removed the obsolete GS1 DataMatrix
  partial-FNC1 fallback in `BarcodeDecodeCheck`.
- Added `LabelForge.ZplEngine` rendering support for `^PM` (horizontal mirror), `^PO`
  (180-degree invert), `^LS` (horizontal label shift), `^IS`/`^IL`/`^ID` (image save, load,
  and delete across multi-`^XA` blocks), and `^TB` (width-wrapped text blocks with height
  clipping, plus `ZplDocumentImport` support).
- Added `^FC` printer-clock import support in `ZplClockFormat` and `ZplDocumentImport`,
  recovering `VariableKind.Clock` (`UsePrinterClock = true`) definitions for exact round-trip
  generation and warning on unsupported clock specifiers or secondary indicators.

### Templates, catalog workflow and ZPL Viewer autocomplete

- Distinguished script function calls (`##@Class.Method(ARGS)##`) from control directives
  (`##@SET_PRINTER(...)##`, `##@PRINT_REGION(...)##`) in `TemplateScanner` and
  `TemplateSubstitutor`: script calls now appear in the Designer **Variables** panel for preview
  sample editing, accept optional CSV columns, and render a compact preview fallback instead of
  vanishing while keeping `UnknownFieldCheck` and CSV required-column checks unchanged.
- Added safe preview and CSV formatting for marker modifiers (`TemplateModifier`): `SUBSTRING(a,b)`
  (1-based inclusive), numeric zero-masks (`@0,000`, `@0.000`, `@000`, `@0,000 [libra]`), and
  date/time formats (`@dd/MM/yyyy`, `@ddMMyyyy`, `@yyyy-MM-dd`) without ever mutating saved
  template markers.
- Updated `CsvTable.LoadFile` to decode BOM, strict UTF-8, and Windows-1252/CP1252 fallback so
  Brazilian/European Excel CSV exports keep accented characters intact.
- Upgraded Designer field autocomplete (`AutoCompleteBox`) with `FLD`/`FN`/`MOD` kind badges,
  field type/origin details, caret-aware mid-string completion, and `@` modifier suggestions;
  added a searchable **Catalog field & macro palette** (`+ Text` and `Insert`) inside the
  Designer **Data** tab.
- Added offline ZPL command (`^`/`~`), catalog field/macro (`##`), and modifier (`@`) autocomplete
  (`ZplCommandCatalog` + AvaloniaEdit `CompletionWindow`, triggered automatically or with
  `Ctrl+Space`) in the ZPL Viewer.
- Added ZPL Viewer **Save / Save As** (`Ctrl+S` / `Ctrl+Shift+S`), lossless **Format ZPL**
  (`ZplFormatter`, single-step undoable in the editor, verified at 0 disagreeing pixels across
  the full corpus), **Export PNG / PDF** (exact physical size), and **Data > CSV preview**
  (`Load CSV...`, `Prev`/`Next`, `Export template CSV...`).
- Added **Export template...** in the Designer **Data > CSV record preview** section to generate a
  ready-to-edit UTF-8 BOM CSV pre-populated with all label variables and current preview samples.

### Documentation, screenshots and release workflow

- Refreshed `docs/images/designer.png` and `docs/images/viewer.png` for the `v0.9.0` UI (including
  the `Tools` menu and `Assistant` inspector tab).
- Updated `README.md`, `docs/FEATURES.md`, `docs/ROADMAP.md`, `docs/STATUS.md`, and
  `docs/CODE-SIGNING.md` to reflect `v0.9.0` capabilities and verification metrics.
- Added GitHub Build Provenance Attestations (`actions/attest-build-provenance@v4`) to
  `.github/workflows/release.yml` and updated `SECURITY.md`, `docs/CODE-SIGNING.md`, and generated
  release notes to document unsigned release verification (`gh attestation verify` and
  `SHA256SUMS.txt`) alongside the opt-in Authenticode signing hooks.

## 0.9.0 (2026-12-06)

### Opt-in in-app AI assistant (`AI20`, `AI21`)

- Added an opt-in **Assistant** tab to the Designer inspector (`AiAssistantViewModel`) that stays
  offline by default until the user enters their own API key and clicks Send.
- Added `IAiSecretStore` / `DpapiAiSecretStore` in `LabelForge.Core` storing API keys encrypted
  for the current Windows user via Windows DPAPI (`CryptProtectData`, never written to `.lfl`
  files, `user-settings.json`, or crash logs).
- Added a provider-agnostic `IAiChatClient` layer in `LabelForge.Ai` with thin HTTP adapters for
  Anthropic Messages API (with ephemeral prompt caching on system prompt and tool definitions,
  defaulting to `claude-haiku-4-5`) and OpenAI-compatible endpoints, reusing the shared
  `LabelForge.Ai` tool layer and `DocumentOps`.
- Proposed edits never mutate the open label mid-turn: the panel shows before/after thumbnails,
  check summaries, and the op list with **Apply (1 undo)** and **Discard**, plus a live
  disclosure line reporting label JSON size, image attachment, and sample-value redaction
  (redacted by default).
- Added offline unit tests (`AiAssistantTests`, 7 tests) and the graded `ai-assistant` E2E
  scenario (23 checks, fake model client, zero network calls) to CI.

### Windows code signing preparation (`J12`)

- Added `SECURITY.md` with vulnerability reporting, SignPath Foundation code signing policy,
  team roles, build provenance, and offline-first privacy policy, plus `docs/CODE-SIGNING.md`.
- Added `-SkipPack` and `-SkipPublish` switches to `scripts/pack-windows.ps1` and opt-in
  SignPath signing + Authenticode verification hooks to `.github/workflows/release.yml`
  (falling back cleanly to unsigned builds until SignPath Foundation secrets are configured).

### Offline ZPL preview fidelity (`LabelForge.ZplEngine`)

- Fixed `GraphicEllipseElementDrawer` and `ZplElementDrawer` to honor `LineColor.White` and `^FR`
  reverse print on `^GE` ellipses (fixing an inherited copy-paste bug that checked
  `ZplGraphicCircle` instead of `ZplGraphicEllipse`) and dispose intermediate SkiaSharp surfaces,
  images, paints, and data buffers.
- Fixed `GraphicDiagonalLineElementDrawer` to render 1-dot diagonals (`^GD` thickness 1) visibly
  with a 1 px stroke instead of a sub-pixel filled parallelogram that rasterized to zero ink.
- Added rectangular Data Matrix (`^BX` aspect ratio `a=2`, with automatic square fallback above
  ISO/IEC 16022 16x48 capacity) and full GS1 DataMatrix escape handling (`g` escape character,
  leading FNC1, mid-payload `_1` -> ASCII 29 GS, and doubled escape unescaping) in
  `DataMatrixZplCommandAnalyzer` and `DataMatrixElementDrawer`.
- Wired `^B2` Interleaved 2 of 5 Mod-10 check digit (`e=Y`) into `FieldDataZplCommandAnalyzer`
  and `Interleaved2of5BarcodeDrawer` (matching `ElementBoundsCalculator` and zebra printer
  zero-padding behavior), and disposed intermediate `SKData`/`SKFont` instances.
- Removed obsolete preview-gap warnings for white `^GE`, 1-dot `^GD`, `^BX a=2` / GS1 `_1`, and
  `^B2 e=Y` from properties, ZPL import, and MCP/assistant guidance.

### Architecture and maintainability

- Split `ZplDocumentImport.cs` into 4 focused partial modules (`ZplDocumentImport.cs`,
  `.Builder.cs`, `.Fields.cs`, `.Graphics.cs`), `DesignerCanvas.cs` into 8 focused partial
  modules (`Viewport`, `Rendering`, `Pointer`, `Selection`, `Gestures`, `ResizeRotate`,
  `Keyboard`), `DesignerViewModel.cs` into 6 focused partial modules (`MediaAndCatalogs`,
  `Printing`, `FileIo`, `Editing`, `PreflightAndRendering`), `DesignerView.axaml.cs` into
  4 focused partial modules (`FileIo`, `Dialogs`, `Shortcuts`), and
  `ElementPropertiesViewModel.cs` into 4 per-category files (`ElementPropertiesViewModel`,
  `TextPropertiesViewModel`, `BarcodePropertiesViewModel`, `ShapeAndImagePropertiesViewModel`)
  with zero behavior change.
- Hardened the local AI bridge named-pipe host and client (`AiBridgeHost`, `AiBridgeClient`)
  using dedicated accept/session threads, pre-allocated listening pipe instances to prevent
  brief pipe disappearance between transient probes and follow-up calls, and non-starving
  connect timeouts.

## 0.8.0 (2026-12-06)

### Photo-to-label reconstruction (`compare_with_image`, AI30)

- Added `PhotoLabelComparison` in `LabelForge.Core` with EXIF uprighting, optional normalized
  cropping, projection-variance small-angle auto-deskew (or explicit rotation), integral-image
  Sauvola adaptive thresholding for uneven lighting, `RenderComparison` ink-box edge metrics,
  side-by-side and 50% blend overlay PNGs, and offline ZXing multi-barcode decoding (including
  connected-component ROI scanning for off-center 2D codes).
- Added the `compare_with_image` tool to `LabelForge.Ai` (15 headless tools total, supporting
  multi-image MCP responses with `--root` path confinement and a 20 MB / 64 MP cap) and the
  `photo-to-label` MCP prompt (5 prompts total, including the dithered `ImageElement` fallback).
- Added 5 synthetic degraded-photo tasks (tilted, blurred, unevenly lit labels across EAN-13,
  Code 128, 300 dpi QR, GS1 DataMatrix, Code 39, and UPC-A) to `tools/LabelForge.Evals`
  (25/25 passing, ink-box edge differences 0.12 to 0.25 mm).

### Live AI bridge (`LabelForge.Mcp --attach`)

- Added `Tools > Allow AI control` (per-machine setting in `UserSettingsStore`, off by default)
  hosting a current-user-only local named pipe (`LabelForge.Ai.<user SID>.<pid>`, zero TCP
  sockets) in the running Designer window, with a clickable `AI connected` status bar badge to
  disconnect active clients.
- Added `LabelForge.Mcp --attach` exposing 8 live tools (`list_windows`, `get_open_label`,
  `get_selection`, `select`, `apply_ops`, `render_open_label`, `open_file`, `save`) alongside
  the 14 headless tools, with single-step undo on `apply_ops`, active-gesture `busy` refusal,
  document-replacement `epoch_mismatch` guards, and `--root` path confinement.
- Added an `--attach` toggle in `Help > Connect an AI assistant...` and the graded `ai-bridge`
  E2E harness scenario in CI.

### Renderer independence and ImageSharp removal

- Replaced the `BinaryKits.Zpl.Viewer` / `BinaryKits.Zpl.Label` NuGet packages with an internal
  SkiaSharp-backed engine (`src/LabelForge.ZplEngine`, MIT-derived from `BinaryKits.Zpl` commit
  `9d316458c33c90608859cc935d3ba1e0c7587be7`) using `SkiaSharpImageConverter` for `^GF` and
  `~DG` bitmaps and disposing decoded graphic bitmaps cleanly.
- Eliminated the transitive `SixLabors.ImageSharp` 3.1.12 dependency and deleted
  `Directory.Build.props` along with all six suppressed NuGet audit advisories.
- Recorded the architecture decision and measured 81-block corpus pixel verification (100%
  identical across all production corpus templates and starters; 25.1% faster total render time)
  in `docs/adr/0001-renderer-independence.md`.

## 0.7.0 (2026-12-03)

### Offline MCP server, machine schema and deterministic AI evals

- Added `LabelSchema` (`src/LabelForge.Core/Io/LabelSchema.cs`) generating a Draft 2020-12
  JSON Schema for `.lfl` envelopes and all ten `Element` subtypes with explicit unit
  descriptions (dots, mm, dpmm), plus `ValidateDocumentJson`.
- Added `DocumentOps` (`src/LabelForge.Core/Editing/DocumentOps.cs`) for atomic
  all-or-nothing document edits (`add`, `update`, `remove`, `move`, `resize`, `rotate`,
  `align`, `distribute`, `group`, `ungroup`, `set_label`, `set_sample`) enforcing locked
  element rules.
- Added the transport-agnostic `src/LabelForge.Ai` tool library (14 offline tools returning
  rendered PNG evidence capped at 1600 px with optional numbered element outlines, plus
  structured `LabelChecks` / `ZplChecks` / `BarcodeDecodeCheck` findings, `--root` path
  confinement, a 2 MB ZPL input cap, and no printing, Labelary upload, or file deletion
  tools).
- Added the zero-dependency offline stdio MCP server `src/LabelForge.Mcp` (JSON-RPC 2.0,
  3 ZPL/preview guide resources, and 4 workflow prompts) and bundled `LabelForge.Mcp.exe`
  alongside `LabelForge.App.exe` in the Windows installer and portable archive.
- Added `Help > Connect an AI assistant...` in the Designer showing copyable Claude Desktop
  JSON and Claude Code CLI registration snippets without editing user configuration files.
- Added the deterministic C# eval harness `tools/LabelForge.Evals` grading 20 synthetic and
  adversarial tasks purely against `LabelForge.Core` (20/20 baseline recorded in
  `docs/evals/README.md`) and wired it into CI.

## 0.6.0 (2026-12-03)

### 2D GS1 (Sunrise 2027) and barcode decode QA

- Added **GS1 DataMatrix** support (`^BX` with explicit escape parameter `g=_` and leading
  FNC1 `_1`), doubling literal underscores while keeping template markers verbatim, importing
  both `_1` and legacy `~1` payloads, validating through `LabelChecks`, and exposing a GS1
  toggle and AI breakdown in the Data Matrix properties panel.
- Added **GS1 Digital Link QR** builder, read-back, and validation on QR elements
  (editable domain defaulting to `id.gs1.org`, canonical Sunrise 2027 qualifier ordering,
  GTIN/SSCC/GLN/GSIN Mod-10 check-digit validation, and template-marker preservation).
- Generated the full **541-entry GS1 Application Identifier catalog** from the official GS1
  Barcode Syntax Dictionary (`2026-01-27`, Apache-2.0) via `scripts/export_gs1_catalog.py`,
  adding Mod-10 check-digit positions, `YYMMDD` / `YYMMD0` date checks, and mandatory /
  mutually exclusive AI pair rules (`req=` / `ex=`).
- Added **Rectangular Data Matrix** (`^BX` aspect ratio `a=2`) with classic ISO/IEC 16022
  ECC 200 footprint sizes (8x18 through 16x48), `.lfl` and ZPL round-trip, and firmware
  x.16.5+ warnings.
- Added **Offline Barcode Decode Check** (`Verify barcodes (decode check)`) in the Preflight
  panel backed by `ZXing.Net` and `SkiaSharp`: decodes each rendered barcode and 2D symbol
  region from the label bitmap to catch clipping, overlap, and payload mismatches (clearly
  noting digital bitmap scope versus thermal ANSI grading).

### Batch CLI, CSV preview and operational polish

- Added a shared Core CSV validation engine (`CsvBatchEngine`, supporting comma and
  semicolon delimiters) and headless CLI (`LabelForge.App print` and `export` with `--data`,
  `--copies`, `--output`, TCP 9100 or Windows RAW queue, pre-validating every row before
  sending anything, and returning script-friendly exit codes 0-4).
- Added a **CSV record preview** browser (`Record 1 / N` without modifying saved markers,
  `Check all rows` with one-click jump to failing records) and `.lfl`-persisted named
  **Test-data scenarios** in the Designer Data tab.
- Added silent daily **startup update checks** (24-hour throttle, offline silent, opt-out
  via `Help > Check for updates on startup`, non-modal status bar notice when installed).
- Added a per-job **Test print** checkbox in the Print flyout that stamps a corner `TEST`
  marker inside the printable area for that print job only (never saved or exported).
- Added a local size-capped rotating **Print Log** (`print-log.jsonl` in `LabelForge.UserData`,
  SHA-256 of exact sent bytes, opt-in ZPL retention off by default) covering Designer,
  Viewer, and CLI printing, plus `File > Print Log...` with `Open` and `Reprint`.
- Added `Insert > Grid / Table...` generating dot-aligned grouped `Box` and `Line` elements
  with minimal `^GB` ZPL output.

## 0.5.0 (2026-12-02)

### Polish, diagnostics and release automation

- The ZPL viewer now classifies renderer diagnostics so commands already handled by
  LabelForge (`^PW`, `^LL`, `^CI`, `^LH`, `^MC`) and non-visual printer controls
  (`^PQ`, `^MD`, `^PR`, `^MM`, `^MN`, `^LT`) no longer appear as unsupported, while
  preview-unrendered commands (`^PM`, `^PO`, `^MU`) and genuinely unsupported commands
  stay reported clearly with a detailed tooltip.
- Standardized decimal separators across numeric inputs, grid menus and status readouts
  (dot decimals matching the English UI and rulers, with thousands grouping disabled on
  inputs so a stray comma cannot multiply a dimension by ten).
- Added outward screen-space clearance to the selection frame and resize handles so
  bottom handles no longer obscure barcode interpretation digits.
- Added local rotating crash logs under `%LocalAppData%/LabelForge.UserData/logs`
  (recording runtime metadata and stack traces only, never label data) plus
  `Help > Copy Diagnostic Info` and `Help > Open Logs Folder`.
- Added `.github/workflows/release.yml` to build, verify notices, package the Windows
  installer and portable archive, generate `SHA256SUMS.txt` and publish GitHub Releases
  automatically on `v*` tags.

### Preflight, printer firmware profiles and legacy CP850 encoding

- Extracted label and raw-ZPL validation into `LabelForge.Core` (`LabelChecks` and
  `ZplChecks`), adding deterministic small-text (`< 1.5 mm`) and die-cut edge proximity
  (`< 1 mm`) advisory checks alongside barcode, GS1, quiet-zone, unknown-field, placement
  and printer checks.
- Added a unified **Preflight** tab in the Designer inspector and a Preflight summary
  button in the status bar; clicking any finding selects and zooms to the affected
  element(s) on the canvas.
- Extended printer profiles with firmware version support, added **Identify (~HI)** next
  to Check status in the network print panel, added **My printers...** in Label setup for
  saving custom/Windows-queue profiles (with exact firmware or a pre-x.14 fallback), and
  added a ZPL II Programming Guide-cited firmware rule table warning when a label uses
  commands gated by newer firmware.
- Added **Legacy CP850 (`^CI0` + `^FH_`)** text encoding in Label setup alongside UTF-8
  (`^CI28`) so Portuguese accented text prints cleanly on older Zebra firmware (pre-x.14),
  keeping template markers verbatim, auto-selecting Legacy CP850 when an older printer
  profile is picked, flagging characters absent from CP850 as Preflight errors, and
  displaying active printer profile and `CP850` in the Designer setup bar.
- Added a local **Virtual printer** mode in the ZPL viewer (TCP 9100, loopback by default
  with opt-in LAN listening) that answers `~HS` and `~HI` queries like a Zebra printer and
  stores captured print jobs locally so they can be opened, imported into the Designer,
  saved as `.zpl`, or compared offline.
- Added offline **Compare two labels** in the ZPL viewer (via `Compare... > Compare with
  ZPL file...` or directly from a Virtual printer capture): renders both labels offline
  with a 3-color pixel overlay (gray = same, blue = current, red = other) and side-by-side
  view, a whitespace-insensitive ZPL command diff, and best-effort template-marker value
  extraction.
- Connected the Designer and ZPL Viewer with one-click **Open in Viewer** and **Edit in
  Designer** actions, added automatic ZPL line highlighting in the Designer's `Generated
  ZPL` pane when an element is selected, added deterministic ZPL command hover explanations
  (`ZplAnnotator`) and clickable `Go to line...` Viewer diagnostics, and added compact
  `Save` / `Undo` / `Redo` quick actions to the Designer setup bar.

### Editing and workspace

- Turning a field that sits wholly on the label keeps it on the label. A quarter turn
  near an edge used to put its origin off the label, which leaves it out of the ZPL;
  a field parked on the pasteboard on purpose stays where it is.
- Same Width and Same Height work on the drawn axes of a rotated field, and the
  quiet-zone check and outline turn with a rotated barcode. EAN-13 and UPC-A zones are
  measured from the bars, so the digit printed outside them no longer counts against
  the margin.
- A QR code's outline matches the symbol drawn for every error correction level and
  data length, including past version 10 and accented text. The outline, the quiet
  zone and the length of continuous labels read it.
- Paste Here near an edge moves a copied group back as one instead of stacking it.
- Recover asks before replacing the open label. Check for Updates asks again about
  edits made while the update downloaded, and runs one check at a time.
- A failed save, export or print is shown ahead of standing warnings in the bar under
  the canvas and is no longer cleared by the next render. Such a message, "Opened ..."
  included, carries the first standing warning beside it, so a label opened with a
  problem says so without a trip to Details. Export ZPL and Export PNG
  report a locked or read-only file instead of closing the app.
- The strip offering an imported file's other labels closes when another label is
  opened, so it cannot re-import the old file over it.
- A label that cannot be opened for the moment (another program holds it, a share is
  offline) stays in the recent files; only a missing file leaves the list.
- Photos placed from a phone follow their EXIF orientation instead of landing sideways.
- The undo history also has a memory budget, keeping at least the last ten steps, so
  a label carrying a large photo no longer holds hundreds of megabytes of history.
- On continuous stock, the die-cut height entered before ticking Continuous survives
  saving and undo, and picking die-cut media shows the media's height.
- Added Help > About (version, source, licenses) and Help > Check for Updates, which
  looks for newer releases on GitHub Releases in an installed copy and asks before it
  restarts. Setup shows a splash while it installs.
- Added a start screen with a new blank label, Open, recent labels and the sample
  starters. It opens when the app starts without a file and can be turned off from
  itself; File > Start Screen opens it at any time.
- Images gain Atkinson, Stucki and Sierra dithering, a threshold slider that lightens
  or darkens any mode, and an Invert option. Labels that do not use them save and
  print exactly as before.
- The creation rail groups Data Matrix and PDF417 under the QR code tool's arrow,
  shows the whole "Shapes" caption beside its arrow, and draws Repeat as a proper
  toggle. The bar under the label no longer repeats its size, which stays in the
  setup bar; it shows "Ready" until there is a warning or message.
- The fitted label is centered in the canvas instead of pinned to the top left, and
  the work area around it is now half the label's size on each side (at least 2 cm).
  Scrolling, panning and zooming stop at its edge, so the view can no longer drift
  into empty space, and the scrollbars match what is reachable.
- The canvas no longer shrinks and re-zooms when the pointer enters it. The pointer
  readout and snapping state share one fixed line below the canvas.
- Unsaved changes are no longer lost without warning. Closing the window, New,
  Open, Open Recent, New from Sample, Import ZPL and picking another label of an
  imported file now ask Save, Don't Save or Cancel. The window title shows the
  label's name, marked with an asterisk while it has unsaved changes, and the full
  path no longer sits in the menu bar.
- Switching to a bitmap font now keeps an existing Auto character-width choice,
  so the generated ZPL continues to use the printer font default.
- Ruler guide insertion now uses the nearest printer dot instead of rounding to a
  whole millimeter. The ruler menu shows the stored position in centimeters.
- Fixed guide drags ignoring the final release position and ruler removal state.
  Guides retain the grab offset, and Escape restores their original position
  without adding an undo step.
- Fixed text edge handles changing the other font dimension in imported labels.
  Height-only resizing also preserves the stored wrapping width outside editor limits.
- Fixed recovery buttons becoming unreadable in the dark theme. The recovery
  banner now follows the selected theme.
- Added labeled tools, a resizable/collapsible inspector with Properties, Elements
  and Data tabs, compact layouts and a separate label-setup dialog.
- Added place-and-type, repeat placement, field search, F2, quick content editing
  in Elements and previous/next field navigation.
- Kept viewer actions, label setup and shortcut help reachable in narrow windows.
- Changed physical measurements to centimeters by default, retaining exact dots
  and showing stored printable values after editing.
- Stabilized transform release/cancellation, deselection, centered/repeated rotation
  and top-left/baseline anchor changes.
- Made text handles resize height, character width or both on the visual axis.
  Text blocks resize wrapping width with horizontal/proportional font changes.
- Added independent bitmap-font height/width multiples and explicit Auto width.
  New text and starters specify width; Auto delegates it to the printer and shows
  a preview estimate.
- Added groups, directional area selection, multi-selection scaling, OS clipboard,
  layer reordering, spacing guides, draw-to-size, image drops and canvas overlays.

### Labels, data and output

- Export PNG and Export PDF show what the canvas shows: sample values, the counter's
  first value and a real date, for the elements that print. They no longer draw
  markers literally or a printer-clock date as its format, and a label the renderer
  cannot draw is reported as an error instead of an empty file.
- A label that turns on Reverse all (`^LR`) or Mirror (`^PM`) ends with a
  settings-only block that turns it back off, so the next job on the printer is not
  reversed or mirrored. Labels that use neither keep their bytes.
- An image larger than the 99,999 bytes `^GF` accepts is sent as a `~DG` download
  recalled by `^XG`, with a warning that the label is now two parts.
- New warnings for field data longer than the 3,072 bytes `^FD` takes, and for a cut
  group that a run numbered by the PC cannot send.
- Negative numbers in the ZPL use an ASCII hyphen whatever the Windows culture.
- Labels, recovery snapshots, presets, field catalogs, settings and recent files are
  written to a temporary file first, so a failed write leaves the previous file whole.
- Added user media presets, corner radius, continuous stock and multi-across layouts.
- Added PDF417, ellipse, diagonal line, rounded boxes and built-in printer fonts.
- Expanded editable import, text blocks, reverse fields, serialized data and graphic
  reuse; import reports unsupported commands/resources.
- Added field catalogs, configurable markers, function-signature completion,
  counters, date/time sources and GS1/check-digit assistance.
- Added exact print-job ZPL alongside ordinary ZPL export, PDF output, print-job
  settings and media handling controls.
- Added TCP status checks, an explicit unchecked path and delivery feedback.
- Added crash recovery, file association and a starter gallery.

### Viewer and rendering

- A graphic recalled as `^XGNAME^FS`, with no magnification, now appears in the
  preview.
- A lone `##` in one field no longer pairs with a marker in the next one, and the
  canvas uses the label's own marker delimiters.
- Import takes `^BQ`'s default magnification for the printer density, reads QR manual
  input, a `\` `^GD` lean and a `^FH` on its own line, needs two hex digits per escape,
  and reports `^FO`/`^FT` justification and a `^BX` without module size. A corrupt
  graphic is dropped with a warning instead of failing the whole import.
- The preview renders from a copy of the label's collections, so editing during a
  render no longer flashes "Collection was modified".
- Cached the ruler text layouts instead of reformatting each label during paint.
  The canvas checks quiet-zone warnings only for selected symbols; the complete
  warning report remains available. The 70 KB paint budget is unchanged.
- Kept selected-label size tied to effective `^PW`/`^LL`, including exact dot counts.
- Tied comparisons to one snapshot and discarded stale responses.
- Rendered magnified `^XG` and bound imported recalls to the active download.
- Fixed bare tilde parameters in `^BX` being misread as commands.
- Improved responsiveness through bounded render work, gesture layers, drawing
  caches and direct output pixel buffers.
- Added synthetic fixtures and nine CI jobs covering build/tests, both designer
  themes, workspace, transforms, centimeters and viewer flows.

### Documentation

- Added a public index, verified status, prioritized roadmap and development guide.
  Reconciled local plans with current source and CI history.
- Removed real-printer validation from the active plan at the maintainer's request;
  retained the documented limit that physical output is unverified.

### Release preparation

- CI builds the benchmark, runs the third-party notices check on a win-x64 publish and
  times out a hung build job. A frozen `.lfl` fixture pins the file format, the unit
  suite runs timing-sensitive tests on their own, and the harness grades recovery,
  startup-file routing and the `.lfl` association instead of only printing them.
- CI treats warnings as errors, NuGet audit advisories included. The five ImageSharp
  3.1.12 advisories that come with BinaryKits are suppressed one by one in
  `Directory.Build.props`, which records why none of them is reachable from the app.
- The installer embeds the .NET 10.0.13 runtime, pinned for self-contained publishes so
  the build machine's SDK cannot swap in a patch whose notices were not reviewed. Its
  license and notice texts are byte-identical to the 10.0.1 ones they replace.

- Added an isolated native QA tool using the production editor/styles to record
  actual display scaling and document/ZPL snapshots. Twelve scale/theme/window
  combinations recorded actual 1.0/1.25/1.5. Compact Light editing/save/reopen
  preserved model/ZPL; the complete native workflow matrix remains open.
  Recent-file storage is now injectable for both native QA and the existing E2E
  runner. CI checks bootstrap/storage isolation alongside the existing suites.
- Added native Velopack dependency notices and the byte-matched WebView2 loader
  license/notice. Packaging verifies the pinned packer and helper binaries;
  changed inputs require notice review. Exact Rust standard-library provenance
  remains open; release-date Rust notices provide supplemental coverage.
- Removed extra thread-pool scheduling from the loopback delivery test after
  a CI receive timeout. Exact UTF-8 bytes, connection closure and receive
  deadlines remain checked; production network printing is unchanged.
- Included complete upstream license and vendor notice texts for 28 runtime
  packages and both embedded fonts. Packaging now rejects missing or altered
  texts and dependency versions absent from the reviewed inventory. Native
  Rust compiler/standard-library provenance remains open.
- Moved user preferences, media, catalogs, recent files and recovery snapshots to
  a separate data directory so installer cleanup cannot remove them. Added legacy
  migration and a migration-only command for use before upgrading older installers.
- Guarded E2E shell-association checks by Windows platform, resolving 11 CA1416 warnings.
- Added viewport/theme/overlay and allocation percentile diagnostics for the paint
  budget assertion without raising its 70 KB limit.
- Set the candidate app version to `0.4.0`. Packaging reads that version by default
  and applies explicit overrides to both app and package.
- Added an output-directory option for rebuilding a candidate without replacing
  earlier packages, and included the existing project, dependency and font notices.
- Recorded native editing/export/viewer and portable recovery evidence. The
  current candidate includes the recovery contrast fix; measured DPI layouts,
  installed-app repair, `.lfl` association, save/export and offline viewer smoke
  checks passed. A Windows uninstall/reinstall cycle preserved recent files and
  restored the app registration and `.lfl` launch. The full per-layout workflow,
  pristine user-profile installation and legacy upgrade checks remain open.

## Earlier tags

| Tag | Date | Reference |
| --- | --- | --- |
| `v0.3.0` | 2026-07-13 | [Source](https://github.com/HenriqueRicieri/LabelForge/tree/v0.3.0) |
| `v0.2.0` | 2026-07-10 | [Source](https://github.com/HenriqueRicieri/LabelForge/tree/v0.2.0) |

See [published releases](https://github.com/HenriqueRicieri/LabelForge/releases)
and [project status](docs/STATUS.md) for the current distribution and verification record.
