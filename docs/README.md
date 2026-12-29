# LabelForge documentation

For the next change, start with the [roadmap](ROADMAP.md). To check what a
download or source build actually does, start with [project status](STATUS.md).

## Current documents

| Question | Where to look |
| --- | --- |
| What comes next and how will we know it works? | [Roadmap](ROADMAP.md) |
| What is released, what is on main and what still needs verification? | [Project status](STATUS.md) |
| What changed in a particular version? | [Changelog](../CHANGELOG.md) and [published releases](https://github.com/HenriqueRicieri/LabelForge/releases) |
| How do I install or use the app? | [Quick start](../README.md) and [feature reference](FEATURES.md) |
| How do I build, test and package it? | [Development guide](DEVELOPMENT.md), [native QA](../tools/LabelForge.NativeQA/README.md) and [AI evaluations](evals/README.md) |
| How do I compare manual and MCP-assisted corrections? | [One-technician trial](evals/TECHNICIAN-TRIAL.md) |
| How do I verify a download or report a concern? | [Code signing and verification](CODE-SIGNING.md) and [security policy](../SECURITY.md) |
| Why is the renderer in the repository? | [Renderer decision](adr/0001-renderer-independence.md) and [third-party notices](../THIRD-PARTY-NOTICES.md) |

## Historical records

The [Windows validation record](RELEASE-VALIDATION.md) and
[draft notes](RELEASE-NOTES-0.4.0-DRAFT.md) describe the unpublished `0.4.0`
candidate. Its checksums, results and outstanding checks belong to that build.

## Keeping the plan current

Keep open work and acceptance checks in the roadmap. When a change lands,
move its user-visible result to the changelog and update the dated status
with the tested revision, evidence and remaining limits. Distinguish source
builds, release packages and physical checks. Link each new candidate record
from status. Use synthetic examples in public documentation. Keep private
labels, internal notes, machine paths and credentials out of the repository.
