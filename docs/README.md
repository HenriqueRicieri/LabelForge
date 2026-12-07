# LabelForge documentation

Start with [Project status](STATUS.md) for the current implementation and verified
baseline. Read [Roadmap](ROADMAP.md) for the planned work order and completion criteria.

| Document | Purpose |
| --- | --- |
| [Project status](STATUS.md) | Implemented behavior, verification, Git/release state and limits |
| [Roadmap](ROADMAP.md) | Planned features, release work order and deferred items |
| [Development guide](DEVELOPMENT.md) | Architecture, build, tests, Git workflow and packaging |
| [Changelog](../CHANGELOG.md) | User-visible changes since the last tagged version |
| [0.4.0 release notes draft](RELEASE-NOTES-0.4.0-DRAFT.md) | Proposed announcement and installation preflight; not published |
| [Validation record](RELEASE-VALIDATION.md) | Native/package results, checksums and remaining release gates |
| [Code signing and verification](CODE-SIGNING.md) | Release verification (`gh attestation verify`, checksums), workflow signing hooks and Authenticode setup |
| [Security policy](../SECURITY.md) | Vulnerability reporting, release verification/signing policy and privacy policy |
| [Application README](../README.md) | Overview, screenshots and quick start |
| [Feature reference](FEATURES.md) | Detailed designer, viewer, template, export and printing behavior |
| [Third-party notices](../THIRD-PARTY-NOTICES.md) | Bundled dependency and font licenses |
| [Native QA guide](../tools/LabelForge.NativeQA/README.md) | Isolated native editor, actual display-scaling records and bootstrap checks |

## Documentation policy

These documents are versioned and safe to publish. Status snapshots name a source
commit and verification date. Roadmap items stay planned until evidence closes them.

The local files `PLAN.md`, `IMPROVEMENTS.md`, `AI-PLAN.md`, `CONVENTIONS.md`,
`docs/archive/`, and the root `CLAUDE.md` remain gitignored. They retain active
local planning, technical notes, implementation history and private development
context. Public docs must not link to those files as though a clean clone contains them.

When behavior changes, update the README and changelog, then status and roadmap if
their conclusions change. Refresh local records too. Keep customer labels, screenshots
of customer content, machine paths and credentials out of published documentation.
Use synthetic examples for shared evidence.
