# Windows code signing and release verification

## Current status

Windows release binaries (`LabelForge.App.exe`, `LabelForge.Mcp.exe`, and
`LabelForge-win-Setup.exe`) are currently **unsigned**. Windows SmartScreen may show an
"Unknown publisher" prompt on first run until Authenticode signing is enabled.

The initial [SignPath Foundation](https://signpath.org/) open-source application was declined on
2026-12-07 because the project is still early in public adoption (community signals such as stars,
forks, and independent external references), with an open invitation to reapply once public
visibility grows.

## Verifying current unsigned releases

Every release built by `.github/workflows/release.yml` runs on GitHub-hosted `windows-latest`
runners and publishes two verifiable integrity artifacts:

1. **GitHub Build Provenance Attestation** (`actions/attest-build-provenance@v4`): proves that the
   exact downloaded file was produced by `.github/workflows/release.yml` in this repository. Verify
   with the GitHub CLI (`gh`):

   ```powershell
   gh attestation verify LabelForge-win-Setup.exe --owner HenriqueRicieri
   gh attestation verify LabelForge-win-Portable.zip --owner HenriqueRicieri
   ```

2. **SHA-256 checksums** (`SHA256SUMS.txt`): compare locally with PowerShell:

   ```powershell
   Get-FileHash LabelForge-win-Setup.exe -Algorithm SHA256
   ```

## Readiness checklist for future Authenticode signing

The repository already satisfies standard open-source code signing requirements:

- **OSI-approved license**: MIT License (`LICENSE`), no dual-licensing and no proprietary code.
  `SixLabors.ImageSharp` was removed in `v0.8.0` (`docs/adr/0001-renderer-independence.md`).
- **Published security, signing, and privacy policies**: `SECURITY.md` at repository root,
  linked from `README.md`.
- **GitHub-hosted reproducible release pipeline**: `.github/workflows/release.yml` runs on
  `windows-latest` with `-warnaserror`, full unit tests, native QA self-check, bundled notice
  verification (`check-third-party-notices.ps1` and `check-velopack-notices.ps1`), and GitHub
  Build Provenance Attestations.
- **Public releases**: Automated GitHub Releases published from `v*` tags on `main`
  (`v0.5.0`, `v0.6.0`, `v0.7.0`, `v0.8.0`, `v0.9.0`, `v0.10.0`).

## SignPath onboarding steps (when eligible)

1. Apply for the open-source program at https://signpath.org/ using the repository URL
   `https://github.com/HenriqueRicieri/LabelForge` and referencing `SECURITY.md`.
2. Install the official **SignPath GitHub App** on the repository so SignPath can verify
   workflow origin and GitHub-hosted runner provenance.
3. In SignPath, create:
   - Project slug: `labelforge` (or override via repository variable `SIGNPATH_PROJECT_SLUG`).
   - Signing policy slug: `release-signing` (or override via `SIGNPATH_SIGNING_POLICY_SLUG`,
     restricted to `v*` tags built from `.github/workflows/release.yml` on `windows-latest`).
   - Two Artifact Configurations:
     - `windows-binaries`: ZIP archive containing `LabelForge.App.exe` and `LabelForge.Mcp.exe`
       (both PE files signed before Velopack packaging).
     - `windows-installer`: PE file `LabelForge-win-Setup.exe` (signed after Velopack packaging).
4. Add repository secrets in GitHub (`Settings > Secrets and variables > Actions`):
   - `SIGNPATH_ORGANIZATION_ID`: SignPath organization UUID.
   - `SIGNPATH_API_TOKEN`: CI user API token scoped to submit signing requests.
5. Optional repository variables if your SignPath slugs differ from the defaults:
   - `SIGNPATH_PROJECT_SLUG` (default: `labelforge`)
   - `SIGNPATH_SIGNING_POLICY_SLUG` (default: `release-signing`)
   - `SIGNPATH_BINARIES_ARTIFACT_CONFIG` (default: `windows-binaries`)
   - `SIGNPATH_INSTALLER_ARTIFACT_CONFIG` (default: `windows-installer`)

## How `.github/workflows/release.yml` signs releases

Packaging depends on the full CI run for the same commit. Manual builds
skip signing and GitHub Release publication, including runs on a tag.
When a `v*` tag is pushed and both SignPath secrets are configured, the
workflow follows these steps.

1. `scripts/pack-windows.ps1 -SkipPack` publishes self-contained `win-x64` binaries into
   `artifacts/publish/win-x64` and verifies `THIRD-PARTY-NOTICES.md`.
2. `LabelForge.App.exe` and `LabelForge.Mcp.exe` are zipped, uploaded via
   `actions/upload-artifact@v4`, submitted to `signpath/github-action-submit-signing-request@v3`
   (`windows-binaries`), copied back into `artifacts/publish/win-x64`, and checked with
   `Get-AuthenticodeSignature`.
3. `scripts/pack-windows.ps1 -SkipPublish` packs the already-signed binaries into
   `LabelForge-win-Setup.exe`, `LabelForge-win-Portable.zip`, and the Velopack update feed so
   installed files and `.nupkg` payloads carry valid Authenticode signatures.
4. `actions/upload-artifact@v7` sends `LabelForge-win-Setup.exe` as a single file
   with `archive: false`. The [SignPath action](https://docs.signpath.io/trusted-build-systems/github)
   uses `skip-decompress: true` for `windows-installer`. The workflow checks
   the signature with `Get-AuthenticodeSignature` before copying the installer
   to `artifacts/release-out`.
5. `SHA256SUMS.txt` is computed from the final signed release artifacts before publishing the
   GitHub Release.

With no SignPath credentials the tag workflow builds unsigned artifacts.
The signing path still needs validation with an approved signing policy.

## Manual signature verification

On Windows with the Windows SDK (`signtool.exe`):

```powershell
signtool verify /pa /v LabelForge-win-Setup.exe
signtool verify /pa /v LabelForge.App.exe
signtool verify /pa /v LabelForge.Mcp.exe
```

Or using PowerShell on any Windows machine:

```powershell
Get-AuthenticodeSignature LabelForge-win-Setup.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
```
