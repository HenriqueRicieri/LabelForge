# Roadmap

Updated 2026-12-26. This is the public work order. See [Project status](STATUS.md)
for tested behavior and workarounds, and the [changelog](../CHANGELOG.md) for history.

The first priority is to protect the original file and the data that reaches a
printer. A correct preview of one label can still hide a change to another
format, a stale CSV row or an incorrect batch total.

## Now

The five [corrections on main](STATUS.md#corrections-on-main) passed a
[local package rehearsal](STATUS.md#windows-package-rehearsal-on-2026-12-26).
The rehearsal uncovered a [project compatibility issue](STATUS.md#project-compatibility)
when switching versions. Use a candidate that includes the fix for both
installer and physical checks. Keep `v0.10.0` precautions in place for
existing installations.

## Release checks

- [Windows packaging](../.github/workflows/release.yml) requires the full
  [CI matrix](../.github/workflows/ci.yml) on the candidate commit, including
  [installation and rollback](DEVELOPMENT.md#windows-installation-test) of
  a separate unsigned build. Verify the actual release files on an isolated
  Windows profile. Check Explorer launch, update detection, legacy migration,
  recovery and rollback. Include v1 projects, a cancelled Code 128 review, a
  recovered copy and a v2 project that the old application must refuse.
  Record the commit, checksums, failures and remaining limitations.
  Repeat the [native helper review](DEVELOPMENT.md#checking-the-velopack-rust-notices)
  if the pinned packaging inputs change.
- For print changes, run the candidate on a real Zebra. Check accents and code
  page carry-over, measure an 80 mm reference, scan Code 128 with and without
  the optional Mod 10 digit, then compare an original and a regenerated label.
  Record printer model, firmware, media, transport and decoded values. Check
  an accented upstream job locally. Prefilled jobs do not exercise substitution.
- If hardware delays the print changes, consider a small file-protection patch
  based on the published tag. Run the relevant package checks on that patch
  and check that its behavior matches `main`. Keep the physical checks open
  for print changes.

## Next

1. **Shorten the Viewer print workflow.** Reuse Windows RAW queue support
   alongside TCP. Keep target, data, quantity and Send visible at 1024 x 640.
   Test a missing queue, cancellation and failure without a duplicate send.
2. **Test assisted troubleshooting with one technician.** Compare time to a
   verified correction with and without MCP. Require review, undo and explicit
   human control of printing before expanding the workflow.
3. **Choose one Designer layout.** Keep the split view opt-in. Compare editing
   an existing field with source open and closed, a long record and creation
   from scratch. Target a 25% reduction in median edit time with no inspector
   tab switches or mistakes identifying the job. Check keyboard navigation,
   accessibility, languages, themes and mixed display scaling. Keep the
   classic default until this is demonstrated. This decision is independent
   of the corrective release.
4. **Trace a mismatch offline.** Link a captured job and the comparison to
   the first changed field, record and ZPL location. Test whether a technician
   can distinguish changed data, changed placement and a printer-only issue.
5. **Try a read-only label library.** Browse, search and validate nested
   folders together. Include duplicate names and broken files. Identify new,
   resolved, persistent and inconclusive findings per file and record, even
   when the total falls.

## Deferred work

| Work | Revisit when |
| --- | --- |
| Revision history, bulk changes and publishing | Folder use is established. Require tested restore and per-file review before bulk writes, then conflict checks and rollback before publishing. |
| Windows distribution | Verify a clean install and reinstall before 1.0. Consider WinGet, Microsoft Store and direct signing when distribution and signing requirements can be met. |
| Import extensions, downloaded fonts and stored formats (`^DF`/`^XF`) | A concrete file loses a required resource or a measured transfer cost justifies printer storage. |
| Operator input masks, HIBC and RFID | A specific workflow requires them and the necessary equipment is available. |
| Preview caching and additional platforms | Native measurements show a bottleneck, or a target platform has a validation and packaging plan. |

When a check passes, record the evidence and any remaining limitation in
[status](STATUS.md). Move user-visible changes to the [changelog](../CHANGELOG.md)
and remove the completed task from this page.
