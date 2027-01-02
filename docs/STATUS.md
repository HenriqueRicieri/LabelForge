# Project status

As of 2027-01-02 the [corrections on main](#corrections-on-main) include
[CSV script result checks](#csv-batches-on-2026-12-27) and the
[project compatibility change](#project-compatibility) that followed the
[first Windows package rehearsal](#windows-package-rehearsal-on-2026-12-26).
The published Windows package still needs the
[precautions below](#known-issues-and-precautions). See the
[roadmap](ROADMAP.md#release-checks) for release checks.

| Revision | What to expect |
| --- | --- |
| [Published Windows release v0.10.0](https://github.com/HenriqueRicieri/LabelForge/releases/tag/v0.10.0) ([`64ea96a`](https://github.com/HenriqueRicieri/LabelForge/commit/64ea96a2fbb4c261418a08620566ee29792ff7b8)) | English UI, visual label design, offline ZPL preview and comparison, CSV batches, Windows installer and portable package with the MCP server. |
| [Reviewed main at `20ad488`](https://github.com/HenriqueRicieri/LabelForge/compare/v0.10.0...20ad488) | 19 commits after the tag. [Changes before the review](#changes-between-the-release-and-the-reviewed-commit) are available from source. |

## Corrections on main

- **Label library.** Tests cover duplicate names in subfolders, unreadable
  inputs, unchanged source bytes, cancellation and a new error on one CSV
  record while the overall count falls. Comparisons use relative paths
  and record and format positions. Reordering rows can change the match.
  Missing inputs remain inconclusive. A cancelled or failed scan retains
  the previous report. The library skips linked directories and checks
  raw ZPL at 8 dots/mm. A scan accepts up to 5,000 files and 64 MiB of
  input, with 8 MiB per file. Matching CSVs allow 256 columns and 2,000
  records. Raw jobs allow 100 formats and 2,000 record/format combinations
  per file. Previews are limited to 24 million pixels. These offline
  checks cannot establish how a physical printer will handle a job.

- **Offline comparison.** The Viewer uses the selected row and format.
  Tests trace a changed value to the second of several fields and distinguish
  a moved origin, a missing format and an unknown character set. The link
  uses the original source location even after inserting `^FH`. Matching
  commands and images still require a physical check if paper differs.
  Technician diagnosis times are unmeasured.

- **Finding and editing a field.** Ctrl+F works in the classic and optional
  split layouts. With two identical markers, the exact field name wins.
  Automated checks moved text to 1 cm at 8 dots/mm, set a 40-dot font
  height, then restored the selection and original ZPL with two undo steps.
  Native checks covered reduced and maximized windows. These checks do
  not measure operator speed or justify changing the default layout.

- **Live editing.** `apply_ops` requires the reviewed `epoch`. An edit,
  undo or redo invalidates older proposals. The live bridge remembers
  up to 128 successful keyed requests. An identical retry returns a
  marked copy of the original response, even after undo. Changing the
  operations or epoch under that key returns `idempotency_conflict`
  without editing the document. The assistant drops delayed suggestions.
  `open_file` refuses to replace unsaved work. Tests use local pipes and
  a simulated assistant. The [trial kit](evals/TECHNICIAN-TRIAL.md)
  checks four synthetic corrections against the original files, approved
  models, ZPL, preview bounds and decoded barcodes. A technician has yet
  to measure the time to a verified correction.

- **Viewer recovery.** An unsaved Viewer edit is stored with its file path,
  CSV path and encoding. Checks cover an interrupted session, a file that
  changed in the meantime, a Latin-1 file and a snapshot that cannot be
  written. On Windows, the text returned after the process was killed.
  The original file stayed intact.
- **Incomplete input.** The virtual printer labels a job as incomplete when
  the connection is reset and keeps the bytes that arrived. Viewer, library
  and assistant checks report a last `^XA` without `^XZ`. Repeated `^XA`
  and stray `^XZ` commands are not reported.
- **Release compatibility.** Tests check that the app and the MCP server
  report the same version, that the migration covers every local store and
  that a print log from `v0.10.0` can still be read and reprinted.
- **Unsaved edits.** Designer compares the original project bytes before
  saving in place. An update asks about unsaved edits in both tabs and
  checks edits made during the download. A failed launch leaves recovery
  active. One window holds a recovery offer until it is answered or that
  window closes. These cases used a simulated updater.
- **Local data.** Windows using the same settings file merge changes to
  different preferences. Named locks coordinate short updates to local
  lists, printer captures and history between instances of this build.
  A damaged store can display defaults, but a later edit cannot replace
  unreadable data. Check file access or restore a good copy before saving.
  A previous build or external editor does not participate in these locks.
- **Interrupted jobs.** A transport failure after writing starts now
  records uncertain delivery, including unchecked TCP, RAW queues and
  reprints. CLI returns `5`. Check the printer before retrying. A failure
  before writing returns `4`. An accepted job is not proof of physical
  output. Loopback and simulated spooler checks cover the failure paths.
  The duplicate-send guard covers one process and one destination name.
- **CSV batches.** Supply the result of each `##@Class.Method(ARG)##` call
  under `@Class.Method(ARG)` or `Class.Method`. The full key takes precedence.
  Empty cells are valid. Missing columns block the whole batch in the CLI
  and MCP `fill_from_csv`. Designer reports them when checking all rows.
  Preview samples and partial template editing remain available.
- **CLI export.** Using the project, template or CSV as `--output` now
  returns exit code 2 without changing either input. On Windows this
  includes hard links. A separate local output is replaced atomically.
  All six collisions and three valid destinations passed the Windows
  command-line check. Omitting `--output` still writes ZPL to stdout.
- **Local files.** Viewer checks disk contents just before replacement,
  including edits with the same length and timestamp. Saving a copy,
  reloading and cancelling were tested separately. Conversion to UTF-8
  requires a copy. A selected format keeps its source protected through
  Designer and Viewer. These checks require local paths and cannot lock
  out concurrent writes by other applications.
- **Viewer printing.** A local receiver verified that previewing the second
  format still sends both (`^PQ2` plus `^PQ5` gives seven labels), and that
  received jobs retain their bytes. A missing column in either format
  blocks the whole send. Changing the document, row, format or destination
  invalidates the review. Viewer and CLI report unknown quantities when
  they cannot resolve `^PQ`. A simulated Windows spooler verified missing
  queues, cancellation, edits during delivery, duplicate clicks, retained
  bytes and partial writes. Both transports fit the native print panel at
  1024 x 640. A real Windows queue and paper output still need a check.
- **Literal field data.** All nine Code 128 examples from the review
  decoded offline to the intended values after raw ZPL batch export.
  The equivalent `.lfl` control still passed. A local receiver verified
  the bytes from Viewer and Designer test print with both `^FH_` and
  `^FH|`. CSV values are plain text. Only complete hex escapes in the
  original template are instructions.
- **Viewer exports.** A delayed export kept the selected record, format
  and 800 x 480 image at 8 dots/mm after a change from 100 x 60 to
  70 x 30 mm. The PDF page stayed at 283 x 170 points after rounding.
  Immediate export uses the selected format's auto-size. Obsolete images
  and errors no longer replace a newer preview.

## Project compatibility

Keep the original `.lfl` before switching versions. Opening a file on
`main` leaves it unchanged on disk. The saved copy uses the lowest
version that preserves the print settings.

| What the project stores | What happens on save |
| --- | --- |
| No field hex indicator and no Code 128 Mod 10 request | Version 1. This includes Interleaved 2 of 5 with its check digit enabled. |
| A `^FH` indicator such as `\|`, or a Code 128 Mod 10 request | Version 2. The `v0.10.0` reader refuses it before it can drop the indicator or change the Code 128 command. |

### When Designer asks about Code 128

Version 1 files can contain the same flag for two different jobs. In
`v0.10.0`, switching from Interleaved 2 of 5 to Code 128 could leave
the flag set. That build still sent `N`. Some development builds sent
`Y` to request an additional Mod 10 digit.

Compare the last parameter in `^BCN,80,Y,N,N` or `^BCN,80,Y,N,Y`
with the original command, or scan a known good label. Choose **No extra
digit** for `N` or **Request Mod 10** for `Y`. The choice applies to all
flagged Code 128 fields. Check each one before printing, especially if the
label needs both behaviors. Save under a new name. CLI and MCP stop on
ambiguous files until a reviewed copy is supplied.

Cancel keeps the current label and any pending recovery offer. Recovery
retains the previous snapshot until the new session writes its own.
Local input paths stay in the recovery store, outside the shared `.lfl`.

For installations that predate `LabelForge.UserData`, use the
[pre-install migration check](DEVELOPMENT.md#windows-packaging) on `main`.
An older command can report success with files still in the installation
folder. The updated command flags conflicting settings, duplicate snapshots
and unreadable or live recovery files. Normal startup still leaves an active
session alone.

## Changes between the release and the reviewed commit

- **Interface.** `View > Language` offers English, Brazilian Portuguese and
  Spanish. The classic Designer is the default. Set `LABELFORGE_HYBRID=1`
  before launch to try the split workspace. Both layouts share property
  editors, selection across the element list and generated ZPL, distribution
  tools and navigation from Preflight.
- **Documents.** Both editors check for unsaved work on close and replacement.
  Designer shows the preview file and record, detaches CSV on a label change
  unless pinned, and keeps the initial record and dimensions during PNG/PDF
  export. Viewer gained the corresponding fixes after this review.
- **Import.** For labels without `^CI`, import assumes code page 850 and
  switches to UTF-8 for text outside that page. It keeps `^FH` indicators
  on marker fields unless they conflict with the GS1 Data Matrix escape.
  It preserves the Code 128 request for an extra Mod 10 digit. The offline
  preview cannot draw that extra digit.
- **Printing.** Designer test print fills preview values and adds a test mark.
  Normal Designer printing and saved templates retain markers. The print
  panel reports job totals. Direct Reprint uses stored bytes. The log retains
  compressed jobs by default up to 20 MB. A printer clock (`^FC`) can still
  produce a different date from identical bytes.

See the [feature reference](FEATURES.md) for workflows and the
[changelog](../CHANGELOG.md) for individual changes.

## Known issues and precautions

In `v0.10.0`, check each script result before printing a CSV batch. Missing
columns can yield sample values in raw ZPL or literal calls in `.lfl` output
while the CLI reports success. Supply the results explicitly and inspect a
separate export. See the [reproduction](#csv-batches-on-2026-12-27).

This table applies to `v0.10.0` and the source at `20ad488`. Both builds
reproduced these issues with disposable data and a local TCP receiver.
For current source behavior see [corrections on main](#corrections-on-main).

| Surface | Observed behavior | Precaution |
| --- | --- | --- |
| CLI export | Using an input as `--output` can replace a project, ZPL template or CSV and report success. | Use a new output path distinct from **all** inputs. Keep originals separately. |
| Viewer save | A save can overwrite a newer external edit. | Use Save As and compare copies when another application edits the same file. Export a selected format to a separate file. |
| Viewer print | A different document can inherit a CSV row. A missing field can receive a sample value, including in another format. Captured text that resembles a marker can be filled. | Clear or reload the CSV and check every format and field before sending. At `20ad488`, use direct Reprint for stored bytes. Opening history in Viewer and choosing Print processes the text again. |
| Template filling | In a `^FH_` field, the literal value `LOTE_41` can be read back as `LOTEA`. Viewer and raw ZPL batches reproduced this. The equivalent `.lfl` batch kept the value. | Check decoded values against the original data, especially when the escape indicator precedes two hex digits. At `20ad488`, check Designer test prints too. |
| CLI quantities | An unresolved variable in `^PQ` can be reported as one label. | Resolve copy counts before relying on a total. |
| Viewer PDF | Changing dimensions during export can combine the original raster with the new page size. | Wait for completion before editing and check the PDF page size. |

## Verification

### CSV batches on 2026-12-27

With a two-row CSV missing `@Label.Code(ID)`, the `v0.10.0` and `38f2d3a`
portable builds both returned exit code 0. A raw `##@Label.Code(ID)@000##`
field became `000` on both records. A project kept the unresolved call.
On the corrected source both CLI paths returned 3, preserved the existing
output file and made zero calls to the test queue. MCP reported both rows
with zero labels and empty ZPL. All 1,803 Release tests passed, including
[batch checks](../tests/LabelForge.Tests/BatchCliTests.cs) and
[CSV header and modifier cases](../tests/LabelForge.Tests/TemplateModifierAndMacroTests.cs).

### Windows helper notices on 2026-12-26

The published vpk 1.2.0 packer and all three x86 helper inputs matched the
[native inventory](../licenses/native-manifest.json). The companion static
library identifies Rust revision `d595fce01` for that build. The
[notice check](DEVELOPMENT.md#checking-the-velopack-rust-notices) matched
18 source notice files after adding three distinct texts for
`compiler_builtins`, `core_arch` and `core_simd`. See the
[evidence and scope](../THIRD-PARTY-NOTICES.md#rust-standard-library).

In the local unsigned `0.10.1-qa.notices` build, the portable ZIP and full
update package both matched the same 270 publish files byte for byte,
including all six Rust notices. Setup contained the full package unchanged.
This check read the installer without running it.

### Installation, updates and recovery on 2026-12-26

- The [Windows job at `63eafbf`](https://github.com/HenriqueRicieri/LabelForge/actions/runs/52035994480/job/160893449410)
  opened different projects through the Windows shell after clean installation,
  upgrade from `v0.10.0` and rollback. It verified the executable, window
  title, recent files and clean exit. All ten protected files matched their
  expected hashes after uninstall. The [test](DEVELOPMENT.md#windows-installation-test)
  used explicit update packages from a separate QA build and the published release.
- Two native Windows sessions used the assemblies from the unsigned
  `0.10.1-qa.0b3775b` portable ZIP. Cancelling Code 128 review preserved
  the label and recovery file. After a restart, the reviewed copy retained
  Mod 10 and still refused to overwrite its source. Saving under a new
  name produced a v2 project that reopened without another prompt.
- An offline test used the update clients from that ZIP and the published
  `v0.10.0` ZIP. With simulated installations and GitHub responses, both
  ignored a prerelease, selected the full QA package when listed as stable
  and rejected a damaged copy. The QA client also declined equal and older
  versions. No update was applied by this test.
- With installation paths and versions simulated, the actual
  [v0.9.0](https://github.com/HenriqueRicieri/LabelForge/releases/tag/v0.9.0)
  client queried GitHub and downloaded the published
  [v0.10.0](https://github.com/HenriqueRicieri/LabelForge/releases/tag/v0.10.0)
  full package into an isolated folder. Its size and SHA-256 matched the
  release. The `v0.10.0` and `0.10.1-qa.notices` clients received no offer
  from the same live feed. The updater was never started.

Repeat the [release checks](ROADMAP.md#release-checks) on the final files,
including Explorer launch, live update detection and recovery.

### Project compatibility on 2026-12-26

- Checked the published portable ZIP against its SHA-256 digest and used
  its actual assemblies to open, save and reopen synthetic projects across
  versions. The old build silently dropped a field hex indicator and sent
  `N` for a requested Code 128 digit. The same build now refuses both v2
  files. Neither original changed. A frozen v1 project stayed byte-for-byte
  identical and an ordinary label produced the same ZPL in both versions.
- A Release build passed 1,787 tests and 115 checks for unsaved work.
  Coverage includes cancelling the review, opening a protected copy,
  recovering after a second interruption, switching between identical
  labels with different sources and failing to write a replacement snapshot.
  Checked the review dialog in English, Brazilian Portuguese and Spanish
  on Windows, including a 1024 x 640 window.
- The unsigned build `0.10.1-qa.06f4160` passed the same archive and
  loopback checks as the [first rehearsal](#windows-package-rehearsal-on-2026-12-26),
  plus CLI, MCP and published-reader checks for v1 and v2.
  [All 12 CI jobs](https://github.com/HenriqueRicieri/LabelForge/actions/runs/51995059705)
  passed. The portable ZIP had SHA-256
  `4b7f70a8d3d21097d932289f217e9661a81453b4401a028b8645b04ef9b0be09`.
- The [stricter migration check](https://github.com/HenriqueRicieri/LabelForge/commit/0c13dfad4fd20c2dcfae6afc9e792be346a13752)
  followed that build. All 1,791 Release tests passed, including migration
  and recovery in temporary directories. See the
  [Windows installation test](DEVELOPMENT.md#windows-installation-test)
  for the separate installer checks.

### Windows package rehearsal on 2026-12-26

The unsigned local build `0.10.1-qa.ee92717` came from a clean checkout of
[`ee92717`](https://github.com/HenriqueRicieri/LabelForge/commit/ee92717df467ab76c9592c692407f77489f8c9c7).
[All 12 CI jobs](https://github.com/HenriqueRicieri/LabelForge/actions/runs/51955418435)
passed on that commit. This rehearsal predates the project compatibility
fix and the change that makes [packaging](../.github/workflows/release.yml)
depend on the full CI matrix.
It produced no GitHub Release.

- Both archives matched the same 267 application and runtime files from
  the Windows publish directory. The feed matched the full package and
  Setup contained that package byte for byte.
- The extracted CLI passed the six file collision and three valid output
  cases. All nine Code 128 exports matched the decoded test outputs both
  in files and on stdout.
- Five prefilled jobs went to a local TCP receiver via the CLI, Viewer
  and reopened Viewer history. The receiver saw the original bytes on
  all 15 sends. All ten Viewer history entries matched.
- This rehearsal inspected Setup without running it. It did not test
  installation, update, rollback, physical printing or upstream encoding.
  The [helper notice review](#windows-helper-notices-on-2026-12-26) followed
  this rehearsal.

<details>
<summary>SHA-256 for this local build only</summary>

```text
3ec953c5a6d658908a5753e12910f117cb46f6ec79be48fc0da6506cd26c3239  LabelForge-win-Setup.exe
234e54febc7afd97e3544c4a37e5dd9ddaa77668bcdfc564a44b52c4170273d6  LabelForge-win-Portable.zip
f0e1e8e6de3452feb061c635111f1ba60d0486cce9c0fc9acdc3d15f893401e9  LabelForge-0.10.1-qa.ee92717-full.nupkg
```

</details>

### Corrections on 2026-12-26

- On Windows, the Release build passed with warnings treated as errors.
  All 1,772 tests and 13 focused headless runs passed. The runs included
  42 Viewer size and export checks, 70 print job checks and 94 checks for
  unsaved changes and file protection. The suites overlap.
- With a simulated file picker open, changing documents left the requested
  PNG and PDF unchanged. Both documents' ZPL and CSV inputs stayed intact.
  Cancelling produced no export.
- These are source checks. Installation, update, rollback and physical
  output remain on the [release checklist](ROADMAP.md#release-checks).

### Review on 2026-12-25

- [CI for the reviewed commit](https://github.com/HenriqueRicieri/LabelForge/actions/runs/50953599443)
  passed all 12 jobs. The [workflow](../.github/workflows/ci.yml) combines a
  build and test job (including 25 deterministic AI evaluations and the
  NativeQA self-check) with eleven headless UI jobs.
- A local Windows Release build with warnings as errors passed. All 1,730
  local tests passed. Twelve focused headless runs also passed, including
  printing, session protection, data, diagnostics, localization and layout.
  These runs overlap and are separate from the CI job count.
- The [older Windows validation record](RELEASE-VALIDATION.md) covers a
  `0.4.0` candidate. New package installation, update and rollback need
  candidate-specific evidence. Native mixed-DPI validation of the split
  Designer and physical thermal output and scanner checks remain open.

## Platform and preview limits

Windows x64 is the packaged platform. Linux and macOS remain unvalidated.
Windows binaries are unsigned and SmartScreen may prompt. See
[release verification](CODE-SIGNING.md) for checksums and attestations.

Font `0` uses Roboto Condensed in preview. Bitmap fonts B/E/F/G/H are
approximations. Automatic character width is estimated and printer-clock
placeholders render literally offline. Offline barcode decoding checks the
bitmap. Thermal contrast and scanner results require paper. Import covers
the supported model and cannot recover downloaded fonts, stored formats
(`^DF`/`^XF`) or graphics held only in printer memory.
