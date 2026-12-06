# Security Policy

## Supported versions

Security fixes are released on the latest `v0.x` minor release built from `main`.

| Version | Supported |
| --- | --- |
| Latest `v0.x` release | Yes |
| Earlier `v0.x` releases | No (upgrade to latest) |

## Reporting a vulnerability

Please do not open a public issue for a security vulnerability. Report it privately through
GitHub Security Advisories at:

https://github.com/HenriqueRicieri/LabelForge/security/advisories/new

Include reproduction steps, affected version or commit hash, and any synthetic ZPL or `.lfl`
sample that demonstrates the issue. Do not attach confidential customer labels or real production
barcodes.

## Code signing policy

Free code signing is provided by [SignPath.io](https://signpath.io/), with certificates issued
by the [SignPath Foundation](https://signpath.org/) open-source program (pending approval and
onboarding).

### Team roles

- **Authors / Committers**: Repository maintainer (`HenriqueRicieri`) and contributors whose
  pull requests are reviewed and merged into `main`.
- **Reviewers / Approvers**: Repository maintainer (`HenriqueRicieri`), who reviews release
  commits, tags, and SignPath signing requests.

### Build and signing provenance

- Signed Windows release binaries (`LabelForge.App.exe`, `LabelForge.Mcp.exe`, and
  `LabelForge-win-Setup.exe`) are built exclusively on GitHub-hosted `windows-latest` runners
  by `.github/workflows/release.yml` from version tags (`v*`) on `main`.
- Self-hosted runners and local developer machines are never used to produce signed releases.
- Third-party dependency licenses and bundled binary manifests are verified automatically in the
  same build workflow before packaging (`scripts/check-third-party-notices.ps1` and
  `scripts/check-velopack-notices.ps1`).
- LabelForge is distributed under the MIT License with zero proprietary components.

## Privacy policy

LabelForge is offline-first by default. It does not collect telemetry, analytics, usage metrics,
or automatic crash reports. Crash logs are written only to the local machine
(`%LocalAppData%\LabelForge.UserData\logs`) and never include label text, ZPL, or variable
sample values.

Network requests happen only when explicitly configured or triggered by the user:

1. **Update checks**: Optional check against GitHub Releases (at most once per 24 hours; can be
   disabled in `Help > Check for updates on startup`). Sends no label content or user identifiers.
2. **Labelary comparison**: Optional action in ZPL Viewer (`Compare with Labelary`) triggered
   explicitly by the user.
3. **Network printing**: Raw TCP 9100 jobs and `~HS`/`~HI` status queries sent only to the
   printer host the user configures.
4. **Optional AI assistant**: Disabled by default. The bundled MCP server (`LabelForge.Mcp.exe`)
   makes zero network calls itself; when live control is enabled (`Tools > Allow AI control`),
   communication stays strictly on a local current-user-only Windows named pipe. The optional
   in-app assistant tab sends requests only after the user explicitly supplies an API key
   (stored encrypted via Windows DPAPI for the current user) and clicks Send, with a disclosure
   summary shown before each request.

Label files (`.lfl`, `.zpl`), customer data, and local print logs are never uploaded without
explicit user action.
