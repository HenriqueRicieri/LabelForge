# LabelForge 0.4.0 release notes (draft)

This is a draft for review. Version 0.4.0 has not been published, signed or connected to
an update feed. The latest local unsigned candidate was built from
[`a774020`](https://github.com/HenriqueRicieri/LabelForge/commit/a77402064a824c0f1a15ef56c08deb0debbdde99)
(2026-10-25) and is the currently installed local copy. See the
[validation record](RELEASE-VALIDATION.md) for package checksums and the checks still
deferred before external distribution.

## What changed since v0.3.0

- **Designer workflow:** added a start screen, labeled creation tools (with Data Matrix
  and PDF417 grouped under QR code), a collapsible inspector, a separate label-setup
  dialog, field search, F2 editing, previous/next field navigation, repeat placement,
  unsaved-changes prompts and a centered, bounded canvas work area.
- **Editing and geometry:** switched default display units to centimeters (with exact
  printer dots available), fixed visual-axis text resizing and Auto-width preservation
  across font changes, added nearest-dot ruler guide placement, kept rotated fields on
  the label when turning near edges, matched QR outlines and rotated barcode quiet zones
  to rendered output, respected EXIF photo orientation, and bounded undo memory.
- **Media, data and graphics:** added user media presets, continuous stock, corner radius,
  multi-across layouts, PDF417, more shapes, built-in printer fonts, field catalogs,
  counters, date/time sources, GS1/check-digit help, and Atkinson/Stucki/Sierra image
  dithering with threshold and invert.
- **Output and viewer:** added exact-size PDF export, separate exact print-job ZPL export,
  preview-consistent PNG/PDF rendering, TCP 9100 delivery/status readback, automatic
  `~DG` download for large graphics, and `^LR`/`^PM` reset blocks.
- **Reliability and packaging:** added theme-aware crash recovery, recent files, `.lfl`
  file association, Help > About, Help > Check for Updates (GitHub Releases via Velopack),
  a Setup splash, and moved user data to `%LocalAppData%/LabelForge.UserData` outside the
  installer directory. Reduced ruler paint allocation to ~6.4 KB/frame and pinned the
  self-contained publish to the .NET 10.0.13 runtime.

The [changelog](../CHANGELOG.md) has the complete user-visible list.

## Installing when a release is available

The Windows package is self-contained for win-x64. A versioned upgrade from 0.3.0 was not
validated for this release. If replacing an older local build that stored user data inside
`%LocalAppData%/LabelForge`, close LabelForge, back up its user JSON files and recovery
folder, and run the portable app's migration-only command before running Setup. Confirm
the expected files appear under `%LocalAppData%/LabelForge.UserData`. The
[development guide](DEVELOPMENT.md#windows-packaging) gives the exact command and
explains why this step must precede an older installer's cleanup. Keep the backup until
your labels and settings reopen successfully.

After installation, open a `.lfl` from Explorer and check that LabelForge starts. The
candidate is currently unsigned; verify its checksum against the
[validation record](RELEASE-VALIDATION.md#latest-candidate-files) before using it.
Help > Check for Updates checks the project's GitHub Releases page; no release has been
published there yet.

## Validation and current limits

This draft is for a possible future distribution. Current use is internal; remaining
external-distribution checks are deferred while it stays that way.

- The `a774020` candidate passed all nine source CI jobs, archive/notice verification, an
  in-place Setup repair over the previous local install, a byte comparison of all 264
  installed files and an installed-app smoke test (`.lfl` association launch, ZPL export,
  Save As, offline viewer and clean close).
- Risk-based native Windows checks covered measured 100/125/150% layouts and targeted
  high-scale compact editing and guide gestures. An exhaustive workflow in every
  scale/theme/window cell remains unverified.
- Clean-profile installation on a fresh Windows account, uninstall/reinstall of the
  `a774020` package, and exact Rust compiler/standard-library provenance for Velopack's
  x86 native helpers remain deferred. Versioned upgrade from `0.3.0` was waived.
- Physical printer and barcode-scanner validation is excluded because hardware is
  unavailable locally; physical output remains unverified.
