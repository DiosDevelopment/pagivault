# Pagivault roadmap

Pagivault 1.6.0 adds bulk role replacement, section branch moves, section splitting and merging, and document-wide reading order. The [changelog](CHANGELOG.md) records shipped features.

## Release cadence

Push to GitHub and publish a minor feature release after every five verified feature implementations. Count each separately usable capability once after its implementation and verification pass. Documentation, tests, and maintenance fixes do not add to the feature count. A release slice can qualify while its broader checklist item still has work remaining.

Each release includes Windows x64 and x86 MSI installers and portable ZIPs, SHA-256 checksums, and release notes. Start the next batch once the release and its downloads are verified on GitHub.

## Version map

Feature counts below start after 1.3.2. Minor versions track release batches. The full roadmap audit tracks all 683 original checklist items independently.

| Version | Release milestone |
| --- | --- |
| **1.3.2** | Starting point for the five-feature cadence |
| **1.4.0** | Features 1–5 |
| **1.5.0** | Features 6–10 |
| **1.6.0** | Features 11–15 |
| **1.7.0** | Features 16–20 |
| **1.8.0** | Features 21–25 |
| **1.9.0** | Features 26–30 |
| **1.10.0** | Features 31–35 |
| **1.11.0 and later 1.x minors** | For minor number M, ship features 5(M - 4) + 1 through 5(M - 3) |
| **2.0.0** | All 683 original items implemented and their acceptance checks verified. This release closes the final batch, including a batch with fewer than five features. |

## Roadmap workstreams

- **Accessibility** covers tag editing, tables, links, reading order, semantic previews, standards coverage and remediation templates.
- **Developer tooling** covers object debugging, structural diffs, content-stream inspection, CLI, SDK, integrations and extensions.
- **Document utilities and editing** cover page organization, conversion, metadata, bookmarks, text and image edits, forms and annotations.
- **Privacy and trust** cover verified redaction, sanitization, signatures, authenticity inspection and document security.
- **Digitization and archival** cover offline OCR, scan cleanup, table extraction, searchable documents and archival conversion.
- **Automation and local intelligence** cover batch work, reusable profiles, hot folders, headless processing, document analysis and remediation suggestions.
- **Print and engineering** cover preflight, color management, print preparation and specialist workflows.
- **Workspace and distribution** cover integrated professional workspaces and supported platform packages.
