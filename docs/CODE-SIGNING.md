# Windows code signing (SignPath Foundation)

LabelForge is prepared for free open-source Authenticode signing through
[SignPath Foundation](https://signpath.org/) and [SignPath.io](https://signpath.io/).

## Eligibility checklist (already satisfied in repo)

- **OSI-approved license**: MIT License (`LICENSE`), no dual-licensing and no proprietary code.
  `SixLabors.ImageSharp` was removed in `v0.8.0` (`docs/adr/0001-renderer-independence.md`).
- **Published security, signing, and privacy policies**: `SECURITY.md` at repository root,
  linked from `README.md`.
- **GitHub-hosted reproducible release pipeline**: `.github/workflows/release.yml` runs on
  `windows-latest` with `-warnaserror`, full unit tests, native QA self-check, and bundled
  notice verification (`check-third-party-notices.ps1` and `check-velopack-notices.ps1`).
- **Public releases**: Automated GitHub Releases published from `v*` tags on `main`
  (`v0.5.0`, `v0.6.0`, `v0.7.0`, `v0.8.0`, `v0.9.0`), with the SignPath Foundation notice
  embedded in generated GitHub Release notes.

## SignPath onboarding steps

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

When `SIGNPATH_ORGANIZATION_ID` and `SIGNPATH_API_TOKEN` are configured:

1. `scripts/pack-windows.ps1 -SkipPack` publishes self-contained `win-x64` binaries into
   `artifacts/publish/win-x64` and verifies `THIRD-PARTY-NOTICES.md`.
2. `LabelForge.App.exe` and `LabelForge.Mcp.exe` are zipped, uploaded via
   `actions/upload-artifact@v4`, submitted to `signpath/github-action-submit-signing-request@v3`
   (`windows-binaries`), copied back into `artifacts/publish/win-x64`, and checked with
   `signtool verify /pa`.
3. `scripts/pack-windows.ps1 -SkipPublish` packs the already-signed binaries into
   `LabelForge-win-Setup.exe`, `LabelForge-win-Portable.zip`, and the Velopack update feed so
   installed files and `.nupkg` payloads carry valid Authenticode signatures.
4. `LabelForge-win-Setup.exe` is uploaded via `actions/upload-artifact@v4`, submitted to
   SignPath (`windows-installer`), verified with `signtool verify /pa`, and copied into
   `artifacts/release-out`.
5. `SHA256SUMS.txt` is computed from the final signed release artifacts before publishing the
   GitHub Release.

When the SignPath secrets are absent (for example, before Foundation approval or on fork dry
runs), the workflow logs that SignPath is not configured and completes an unsigned build cleanly.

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
