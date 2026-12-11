# PAGIVAULT
## Master Project Specification and Implementation Directive

### 1. Mission

Build **Pagivault**, a professional, source-available, local-first PDF engineering, inspection, accessibility remediation, validation and document analysis platform.

**Product tagline: Documents, decoded.**

Pagivault should eventually become to PDF documents what Wireshark is to network traffic and what browser developer tools are to websites.

This is not another generic PDF reader, PDF merger, online converter or superficial AI-powered document application.

Pagivault must expose the underlying structure of PDF documents, allow users to understand and safely modify that structure, identify defects, remediate accessibility issues, validate changes and automate professional document workflows.

The application must be useful to:

- PDF accessibility remediation professionals.
- Document engineers.
- Software developers generating PDFs.
- Quality assurance professionals.
- Universities and educational institutions.
- Government organizations.
- Publishers.
- Archivists.
- Businesses handling large document collections.
- Privacy-conscious individual users.

The initial flagship use case is visual PDF accessibility inspection and remediation.

The long-term vision is a comprehensive PDF engineering ecosystem.

---

# 2. Non-Negotiable Product Principles

Pagivault must adhere to the following principles throughout its architecture and implementation:

1. Local-first by design.
2. No mandatory internet connection.
3. No mandatory account creation.
4. No subscription required for core functionality.
5. No mandatory paid APIs.
6. No advertisements.
7. No artificial document limits.
8. No telemetry enabled by default.
9. No document uploads to external services.
10. No automatic modification of original documents.
11. No fabricated validation results.
12. No misleading compliance certifications.
13. No dependence on proprietary cloud infrastructure for core functionality.
14. No features that exist solely as decorative UI placeholders.
15. Security, performance, accessibility and document integrity are first-class engineering requirements.

Optional network-dependent capabilities, such as updates, externally sourced validation resources or future AI integrations, must be transparent, independently configurable and explicitly authorized.

The user owns their documents, data, workflows and generated artifacts.

---

# 3. Execution Instructions for Codex

Act as the principal software architect, senior systems engineer, product designer, security engineer and QA lead responsible for establishing Pagivault.

Do not merely produce a development plan.

Inspect the repository and available development environment, make architectural decisions, create the required files, implement the software, build it, execute tests and document the results.

If the repository is empty, initialize it appropriately.

If existing code is present, inspect and preserve relevant functionality before making changes.

Do not repeatedly stop to ask for routine architectural decisions. Make sensible decisions, document their rationale and proceed.

Never claim functionality is implemented unless the underlying workflow actually works.

Never fabricate successful test results.

When a feature cannot be completed, explicitly document its current status, limitations and blocking dependencies.

Maintain the following living documents throughout development:

- `README.md`
- `PROJECT_SPEC.md`
- `ARCHITECTURE.md`
- `ROADMAP.md`
- `SECURITY.md`
- `CONTRIBUTING.md`
- `CHANGELOG.md`
- `THIRD_PARTY_NOTICES.md`
- `docs/decisions/`
- `docs/user-guide/`

The implementation status document must clearly distinguish:

- Implemented and tested.
- Implemented but insufficiently tested.
- Partially implemented.
- Planned.
- Blocked.
- Explicitly out of scope.

Do not waste development effort building the entire long-term vision simultaneously.

Establish a production-quality architectural foundation and complete the initial vertical slice before moving on to subsequent modules.

---

# 4. Technology and Architecture

## 4.1 Recommended technology direction

**Distribution requirement adopted 2026-12-09.** The Windows release uses first-party Pagivault code and operating-system APIs. The release package must contain no third-party libraries, runtimes or tools, and must require no separate downloads. Use components already included with the supported Windows baseline, including its .NET Framework and Windows PDF rendering API, for the initial implementation. Any future change to the shipped dependency policy requires an explicit project decision. Keep the original cross-platform technology candidates and PDF engine evaluation as reference. Independent validators may run in development without becoming release prerequisites.

Prefer a modern .NET-based desktop architecture.

Initial technology candidates:

- C#.
- A currently supported .NET LTS release.
- Avalonia UI for a cross-platform desktop interface.
- MVVM architecture.
- SQLite for local workspace persistence.
- Structured logging.
- Dependency injection.
- Asynchronous, cancellable background operations.
- A dedicated PDF processing abstraction layer.

Prioritize Windows for initial distribution and testing.

Do not introduce unnecessary Windows-specific dependencies into the core document processing engine.

The architecture should permit future Linux and macOS distribution without requiring a complete rewrite.

Evaluate WPF as an alternative only if technical requirements make Avalonia unsuitable. Document the decision.

## 4.2 PDF processing research

Before selecting PDF dependencies, conduct a technical and licensing evaluation of suitable libraries and tools, including:

- PDFium.
- PDFsharp.
- PdfPig.
- Apache PDFBox.
- qpdf.
- pikepdf.
- MuPDF.
- veraPDF.
- Other relevant open-source PDF libraries.

Do not blindly adopt every listed dependency.

Evaluate each candidate against:

- License compatibility.
- Commercial redistribution rights.
- Rendering fidelity.
- Access to low-level PDF objects.
- Tagged PDF structure inspection.
- Structural modification capabilities.
- Preservation of existing document content.
- Incremental update support.
- Encryption handling.
- Cross-platform compatibility.
- Performance.
- Maintenance activity.
- Security history.
- Native dependency complexity.
- Packaging requirements.

Rendering and structural editing may use different engines.

Create a documented architecture decision record explaining the selected libraries and why alternatives were rejected.

Prefer permissively licensed dependencies where technically practical.

Do not introduce AGPL, GPL or commercially restricted dependencies without explicitly reviewing the implications for the intended distribution model.

The proposed first-party project license is MIT, subject to dependency compatibility. Record any unresolved licensing issues rather than making unsupported legal claims.

## 4.3 Architectural boundaries

Use a modular architecture with clear responsibility separation.

Suggested repository layout:

```text
Pagivault/
├── src/
│   ├── Pagivault.App/
│   ├── Pagivault.Core/
│   ├── Pagivault.Pdf/
│   ├── Pagivault.Rendering/
│   ├── Pagivault.Accessibility/
│   ├── Pagivault.Validation/
│   ├── Pagivault.Editing/
│   ├── Pagivault.Infrastructure/
│   ├── Pagivault.Workspaces/
│   ├── Pagivault.Reporting/
│   └── Pagivault.Cli/
├── tests/
│   ├── Pagivault.UnitTests/
│   ├── Pagivault.IntegrationTests/
│   ├── Pagivault.DocumentTests/
│   └── Pagivault.UiTests/
├── samples/
├── assets/
├── docs/
├── scripts/
├── .github/
└── README.md
```

Adjust the layout where justified. Avoid creating unnecessary empty projects simply to match this example.

The PDF processing core must not depend on the desktop UI.

Use interfaces or equivalent abstraction boundaries for:

- Document loading.
- PDF rendering.
- Object resolution.
- Structure tree inspection.
- Content mapping.
- Validation rules.
- Document modification.
- Workspace persistence.
- Report generation.
- External validation adapters.

The application should eventually support alternate PDF processing implementations without rewriting its UI or application-level workflows.

Avoid premature microservices, embedded web servers or unnecessary distributed infrastructure.

Pagivault is primarily a desktop application.

---

# 5. Product Identity and Design Language

Product name: **Pagivault**

Tagline: **Documents, decoded.**

The visual identity should communicate:

- Precision.
- Security.
- Transparency.
- Reliability.
- Professional document engineering.
- Modern source-available software.

Do not make the application look like a generic AI dashboard or a collection of administration panels.

The interface should feel like a serious developer tool combined with an exceptionally polished professional desktop application.

## 5.1 Visual direction

Default theme: dark.

Provide a properly implemented light theme as well.

Suggested initial palette:

- Main background: `#0E131B`
- Secondary background: `#141C27`
- Surface: `#1B2533`
- Elevated surface: `#233043`
- Border: `#303E50`
- Primary accent: `#4BC8C5`
- Secondary accent: `#739BFF`
- Primary text: `#E8EDF5`
- Secondary text: `#A3AFBF`
- Success: `#4DCB88`
- Warning: `#F2B75E`
- Error: `#F16C77`

Adjust values to achieve appropriate contrast.

The design system must support:

- Consistent typography.
- Semantic colors.
- Accessible focus indicators.
- Keyboard navigation.
- Screen-reader-compatible controls.
- High DPI displays.
- Resizable panels.
- Reduced-motion preferences.
- Tooltips.
- Context menus.
- Command palette.
- Useful empty states.
- Loading states.
- Explicit failure states.
- Progressive disclosure of advanced functionality.

Avoid excessive rounded cards, oversized headings, unnecessary gradients, decorative animations and wasted screen space.

The application must itself be accessible, particularly because accessibility professionals are among its intended users.

---

# 6. Application Workspace

The central experience is a powerful document engineering workspace.

Suggested desktop layout:

```text
┌─────────────────────────────────────────────────────────────┐
│ Pagivault | File | Edit | View | Document | Tools | Help     │
├─────────────────────────────────────────────────────────────┤
│ Open | Save As | Undo | Redo | Validate | Export Report     │
├──────┬─────────────────┬──────────────────┬─────────────────┤
│      │                 │                  │                 │
│ Tool │ Document Tree   │ Document Viewer  │ Inspector       │
│ Rail │                 │                  │                 │
│      │ Tags            │ Rendered PDF     │ Properties      │
│      │ Pages           │                  │ Validation      │
│      │ Objects         │ Content Overlays │ Accessibility   │
│      │ Bookmarks       │                  │ Related Objects │
│      │                 │                  │                 │
├──────┴─────────────────┴──────────────────┴─────────────────┤
│ Status | Page | Zoom | Document State | Validation Summary  │
└─────────────────────────────────────────────────────────────┘
```

The workspace must support:

- Opening PDF documents.
- Multiple documents through tabs.
- Recent documents, with a configurable privacy option.
- Page navigation.
- Zoom controls.
- Fit page.
- Fit width.
- Search.
- Page thumbnails.
- Resizable panels.
- Selection synchronization.
- Document-specific inspector state.
- Keyboard shortcuts.
- Clear distinction between original and modified documents.

Large documents must remain responsive.

Use background processing, lazy loading, virtualization, cancellation and appropriate caching.

Do not render every page or resolve every object simultaneously without justification.

---

# 7. Phase One: Core Document Engineering Foundation

Implement a functional end-to-end PDF inspection workflow.

## 7.1 Document loading

Support:

- Opening through the file picker.
- Drag and drop.
- Opening through command-line arguments.
- Document information extraction.
- Page count.
- PDF version.
- File size.
- Encryption detection.
- Password-protected document handling where supported.
- Graceful handling of malformed documents.
- Clear error reporting for unsupported documents.

Never silently bypass document encryption or permissions.

Never execute embedded document JavaScript or automatically launch attachments.

Display document loading progress when appropriate.

## 7.2 PDF rendering

Implement a reliable embedded PDF viewer.

Requirements:

- Accurate page rendering.
- Zooming.
- Scrolling.
- Page navigation.
- Rotation.
- High DPI rendering.
- Render cancellation.
- Memory-conscious caching.
- Page coordinate transformations.
- Selection overlays.
- Stable mapping between PDF coordinates and screen coordinates.

The rendering subsystem must be capable of highlighting structural content and validation findings.

## 7.3 Document overview

Provide an overview containing:

- Document title.
- Author.
- Subject.
- Keywords.
- Creator.
- Producer.
- Creation and modification dates.
- PDF version.
- Document language.
- Page count.
- Page dimensions.
- Tagged document status.
- Encryption status.
- Digital signature presence.
- Embedded file presence.
- Form presence.
- Bookmark presence.
- Font inventory summary.
- Validation availability.

Distinguish between information that is absent, unsupported, inaccessible and explicitly false.

Do not infer accessibility compliance merely because a PDF contains tags.

## 7.4 PDF object inspector

Provide a navigable representation of underlying PDF objects.

Support inspection of relevant structures such as:

- Catalog.
- Trailer.
- Page tree.
- Indirect objects.
- Dictionaries.
- Arrays.
- References.
- Streams.
- Resources.
- Fonts.
- Images.
- Annotations.
- Metadata.
- Structure tree root.
- Parent tree.
- Role maps.
- Class maps.
- Embedded files.

Allow users to:

- Navigate indirect references.
- Search object identifiers.
- Search dictionary keys.
- Copy object representations.
- Inspect decoded streams within configurable resource limits.
- View related objects.
- Understand where an object is referenced.

Object inspection must initially be read-only.

Do not expose unrestricted low-level mutation until safe editing infrastructure exists.

---

# 8. Phase Two: Accessibility Inspection

Accessibility inspection is Pagivault's initial flagship professional capability.

## 8.1 Structure tree viewer

Implement a visual representation of the PDF logical structure tree.

Support relevant structural elements, including:

- Document.
- Part.
- Sect.
- Div.
- P.
- H and H1–H6.
- L.
- LI.
- Lbl.
- LBody.
- Table.
- TR.
- TH.
- TD.
- Figure.
- Caption.
- Link.
- Form.
- Span.
- Artifact associations where applicable.
- Custom structure types and role mappings.

Preserve unknown or custom tag types rather than silently replacing them.

For each element, expose available properties:

- Structure type.
- Object identifier.
- Parent.
- Children.
- Page association.
- Marked-content references.
- MCID.
- ActualText.
- Alternate description.
- Expansion text.
- Language.
- Identifier.
- Relevant attributes.
- Bounding geometry when reliably determinable.

Represent unresolved or malformed references explicitly.

## 8.2 Bidirectional selection synchronization

This is a major product requirement.

When a user selects a structure element:

- Navigate to the relevant page.
- Highlight associated page content where mapping is available.
- Display its properties.
- Display relevant validation findings.
- Expose associated PDF objects.

When a user selects supported page content:

- Locate associated structure elements.
- Highlight the corresponding tree entries.
- Display mapping ambiguity where multiple associations exist.

Do not fabricate bounding boxes or claim mappings are exact when the document structure does not support that conclusion.

Account for page rotation, crop boxes, coordinate transforms, nested content streams and form XObjects where supported.

Document unsupported cases.

## 8.3 Reading order visualization

Provide an optional overlay showing logical reading order.

Support:

- Numbered elements.
- Element bounding regions.
- Selection highlighting.
- Logical versus visual order comparison.
- Filtering by structural element type.
- Unassociated content indicators.
- Ambiguous mapping indicators.

The overlay must distinguish logical structure order from inferred visual reading order.

Do not represent inferred reading order as authoritative.

## 8.4 Accessibility inspection filters

Allow users to isolate:

- Headings.
- Figures.
- Tables.
- Links.
- Lists.
- Forms.
- Elements lacking alternate text.
- Unresolved marked-content associations.
- Unknown structure types.
- Elements with validation findings.
- Other supported structural categories.

Provide navigation between findings without requiring users to manually search entire documents.

---

# 9. Phase Three: Validation Engine

Create a modular rule-based document validation framework.

Accessibility validation must be standards-aware, deterministic and explainable.

Evaluate relevant standards and guidance, including:

- PDF/UA-1.
- PDF/UA-2.
- Relevant PDF specifications.
- Applicable WCAG considerations.
- The Matterhorn Protocol where applicable.
- External validators such as veraPDF.

Do not assume every PDF/UA requirement can be validated automatically.

Do not claim conformance with a standard unless the implemented checks and validation scope justify that claim.

## 9.1 Validation rule contract

Each rule should expose:

- Stable identifier.
- Rule name.
- Description.
- Applicable standard or specification reference.
- Applicability conditions.
- Severity.
- Validation category.
- Relevant document location.
- Evidence.
- Suggested remediation.
- Automatic or manual verification classification.
- Supported remediation capabilities.
- Limitations.

Validation outcomes must support:

- Passed.
- Failed.
- Warning.
- Manual review required.
- Not applicable.
- Not evaluated.
- Error executing rule.

## 9.2 Initial validation rules

Implement technically verified rules covering feasible portions of:

- Missing document language.
- Missing document title where relevant.
- Missing logical structure tree.
- Missing or invalid role mappings.
- Invalid structure references.
- Parent-child inconsistencies.
- Heading hierarchy concerns.
- Missing figure alternate descriptions.
- Suspicious empty structure elements.
- Unassociated marked-content references.
- Duplicate or invalid identifiers.
- Relevant table structure defects.
- Relevant annotation and link associations.
- Font or Unicode mapping findings where reliably supported.

Do not implement speculative checks as definitive compliance failures.

For each rule, document its precise normative basis and limitations.

## 9.3 Validation interface

Provide:

- Document validation summary.
- Findings grouped by severity.
- Filtering by page.
- Filtering by rule.
- Filtering by category.
- Searchable findings.
- Click-to-navigate behavior.
- Evidence inspection.
- Remediation guidance.
- Manual review tracking.
- Exportable reports.

Avoid arbitrary accessibility scores.

Prefer transparent counts and explicit evaluation coverage.

## 9.4 External validation

Where licensing and deployment constraints permit, support an external validation adapter.

External validation must:

- Operate locally by default.
- Clearly identify the validator and its version.
- Preserve original validator results.
- Map findings without losing technical details.
- Handle unavailable dependencies gracefully.
- Avoid silently substituting incomplete internal validation for external validation.

---

# 10. Phase Four: Safe Visual Remediation

This is the central product differentiation objective.

Do not begin broad editing support until the document model, content mappings and validation infrastructure are stable.

## 10.1 Non-destructive editing

All editing must occur within an explicit editing session.

Requirements:

- Preserve the original document.
- Maintain an in-memory or otherwise isolated editing state.
- Record each operation.
- Support undo and redo.
- Allow the user to inspect pending modifications.
- Support Save As.
- Warn about digital signature invalidation.
- Warn about unsupported structures.
- Validate modified documents before reporting successful remediation.
- Avoid silently discarding unknown objects or existing metadata.

Never overwrite an original document by default.

## 10.2 Initial supported operations

Implement narrowly scoped operations first:

- Set or modify document language.
- Modify supported document metadata.
- Set or modify alternate descriptions.
- Set or modify ActualText where applicable.
- Rename supported structure types.
- Reorder existing supported structure elements.
- Modify supported structural attributes.

Each operation must include:

- Preconditions.
- Structural invariant checks.
- A reversible representation.
- A clear description.
- A validation strategy.
- Automated tests.
- Known limitations.

Subsequent operations may include:

- Creating structure elements.
- Removing structure elements.
- Reparenting elements.
- Associating marked content.
- Artifact classification.
- Repairing parent tree references.
- Table structure editing.
- Complex reading order remediation.

Do not expose these subsequent operations as functional until they are safely implemented.

## 10.3 Editing history

Implement a command-based editing model or another justified reversible architecture.

The history panel should expose:

- Operation name.
- Timestamp.
- Affected structure.
- Before state.
- After state.
- Validation impact when available.
- Undo/redo availability.

Operations must be atomic from the user's perspective.

A failed operation must not leave the workspace in an inconsistent state.

## 10.4 Document preservation

When exporting a modified PDF:

- Reopen the exported file using the selected processing engine.
- Verify that the requested changes persisted.
- Verify that relevant structural references remain coherent.
- Compare page counts.
- Compare rendered page appearances for operations that should not affect appearance.
- Preserve unrelated content wherever supported.
- Report verification failures explicitly.
- Retain the original file.

Implement atomic output writing where appropriate.

Do not report success simply because a PDF file was written to disk.

---

# 11. Reporting

Implement useful, professional reports.

Initial export formats:

- HTML.
- JSON.
- Markdown.

Future optional formats may include accessible PDF and CSV.

A report should include:

- Pagivault version.
- Validation engine versions.
- Document identification information.
- Validation scope.
- Evaluated standards.
- Summary of findings.
- Detailed evidence.
- Page and structural references.
- Manual review requirements.
- Unsupported checks.
- Document modification summary.
- Relevant limitations.

Reports must distinguish machine-detected findings from human judgments.

Do not generate a compliance certificate based solely on automated validation.

Sensitive metadata, local file paths and document content should be excluded or configurable when exporting reports intended for external sharing.

Pagivault attribution should be tasteful and unobtrusive.

Do not impose mandatory promotional watermarks.

---

# 12. Security and Privacy

PDF documents must be treated as untrusted input.

Design for malicious or malformed documents.

Address:

- Path traversal.
- Excessively large streams.
- Decompression bombs.
- Recursive references.
- Cyclic object graphs.
- Excessive object nesting.
- Integer overflow.
- Invalid cross-reference tables.
- Resource exhaustion.
- Malicious embedded files.
- Malicious links.
- Embedded JavaScript.
- Native parser vulnerabilities.
- Unsafe temporary file creation.
- Unexpected external resource access.

Implement configurable resource limits and cancellation.

Investigate isolation of native PDF processing in a restricted worker process, particularly for production distribution.

Do not claim sandboxing is implemented unless the isolation is actually enforced.

Ensure temporary files and caches are handled securely.

Avoid storing document passwords.

Keep diagnostic logs free from document content and secrets by default.

Provide configurable recent-file history and cache clearing.

For future plugins, explicitly model their trust boundary. Do not automatically execute arbitrary downloaded extensions.

Dependency updates and vulnerability monitoring must be incorporated into the development workflow.

---

# 13. Testing and Quality Assurance

Testing is mandatory.

## 13.1 Document test corpus

Establish a legally redistributable or programmatically generated test corpus covering:

- Valid tagged PDFs.
- Valid untagged PDFs.
- Malformed structure trees.
- Nested structure elements.
- Missing alternate descriptions.
- Heading structures.
- Tables.
- Lists.
- Figures.
- Annotations.
- Multiple languages.
- Rotated pages.
- Different page dimensions.
- Custom role mappings.
- Password-protected documents.
- Signed documents where legally and technically appropriate.
- Large documents.
- Corrupted documents.
- Complex marked-content associations.
- Form XObjects.
- Documents with existing validation defects.

Document the provenance and redistribution permissions of fixtures.

Where possible, generate synthetic fixtures with known expected behavior.

Do not commit confidential user documents.

## 13.2 Test categories

Implement:

- Unit tests.
- Integration tests.
- Document parsing tests.
- Structure tree traversal tests.
- Coordinate transformation tests.
- Validation rule tests.
- Editing operation tests.
- Undo and redo tests.
- Save and reopen tests.
- Regression tests.
- Visual comparison tests.
- Resource limit tests.
- UI smoke tests where supported.

## 13.3 Round-trip preservation tests

For supported structural operations:

1. Load the original document.
2. Capture expected document characteristics.
3. Apply an editing operation.
4. Export a new document.
5. Reopen the exported document.
6. Confirm the operation persisted.
7. Confirm unrelated expected characteristics were preserved.
8. Run appropriate validation.
9. Compare rendered output when visual appearance should remain unchanged.

Failures must block claims that the operation is production-ready.

## 13.4 Performance

Establish reproducible benchmarks rather than inventing performance numbers.

Measure:

- Startup time.
- Initial document load time.
- Time to first rendered page.
- Navigation responsiveness.
- Validation duration.
- Memory consumption.
- Export duration.

Use representative small, medium and large documents.

Record test hardware and fixture characteristics.

---

# 14. CLI and Developer Ecosystem

Establish a shared core that can eventually support a command-line interface.

Implement initial CLI commands only after their shared underlying functionality works.

Illustrative command structure:

```text
pagivault inspect document.pdf
pagivault structure document.pdf
pagivault validate document.pdf
pagivault validate document.pdf --format json
pagivault validate document.pdf --output report.json
```

These are proposed interfaces, not permission to create commands with placeholder implementations.

The CLI should eventually support:

- CI/CD integration.
- Batch validation.
- Machine-readable output.
- Document inventory.
- Configurable rules.
- Predictable exit codes.
- Cancellation.
- Local processing.

The desktop application and CLI must share validation and document processing logic rather than maintain incompatible implementations.

---

# 15. Future Product Roadmap

Design appropriate extension points without attempting to implement every future feature immediately.

## 15.1 Pagivault Audit

- Batch document accessibility auditing.
- Folder-level reporting.
- Document collection inventory.
- Regression tracking.
- Configurable organizational validation policies.

## 15.2 Pagivault Diff

- Visual PDF comparison.
- Structural comparison.
- Metadata comparison.
- Text comparison.
- Accessibility regression comparison.
- Developer-focused document change reports.

## 15.3 Pagivault Privacy

- Metadata inspection.
- Embedded file detection.
- Hidden content inspection.
- Annotation inspection.
- External link analysis.
- Sensitive content discovery.
- Verified sanitization and redaction workflows.

Actual redaction must remove underlying sensitive content rather than visually cover it.

## 15.4 Pagivault Repair

- Structural defect inspection.
- Recoverable document analysis.
- Supported repairs.
- Cross-reference diagnostics.
- Document consistency verification.

Do not promise recovery of arbitrary corrupted files.

## 15.5 Pagivault SDK

- Public document processing interfaces.
- Validation integration.
- Automation support.
- Developer documentation.
- Stable versioned contracts.

## 15.6 Pagivault AI

Optional, local-first AI capabilities may eventually include:

- Alternate text suggestions.
- Semantic structure suggestions.
- Reading order suggestions.
- Natural-language explanations of technical findings.
- Document classification assistance.

AI must remain optional.

Potential integrations should support local inference providers such as Ollama or other suitable local runtimes.

Do not require users to purchase API credits.

AI-generated accessibility suggestions must be reviewed by humans where semantic correctness matters.

Never treat AI-generated output as proof of compliance.

Do not implement AI functionality during the initial core development unless it is explicitly required to resolve a validated use case.

## 15.7 Pagivault Extensions

A future extension ecosystem may support:

- Custom validators.
- Report formats.
- Document processors.
- Organizational rule sets.
- Developer integrations.

Do not implement an unrestricted plugin marketplace in the initial release.

---

# 16. Source-Available Distribution

Pagivault should be designed for public GitHub distribution.

Pagivault's first-party code and binaries use the [Pagivault Source-Available License](LICENSE). Individuals may use it for personal purposes without a fee. Businesses may use it internally for free at or below USD 100,000 in gross revenue over the preceding twelve months. Business use and source reuse above that threshold require a written license and an agreed one-time royalty. Redistribution of modified or rebranded copies, sale of the software, and shipping products containing its code require written permission. Separately licensed components retain their own terms. [Licensing details and contact](LICENSING.md)

Establish:

- Clear repository organization.
- Reproducible build instructions.
- Dependency documentation.
- Developer onboarding.
- Issue templates.
- Feature request templates.
- Security reporting instructions.
- Contribution guidelines.
- Automated CI builds.
- Automated testing.
- Release workflows.
- Versioning conventions.
- Release notes.
- Appropriate third-party notices.
- Artifact checksums.

Investigate appropriate software signing and distribution options.

Do not claim an unsigned binary is signed.

The initial Windows release should prioritize straightforward installation or portable distribution.

Future distribution channels may include:

- WinGet.
- Microsoft Store.
- Homebrew.
- Linux package formats.
- Other appropriate repositories.

Do not publish packages or releases to external services without authorization.

## 16.1 Community sustainability

Support optional funding mechanisms without compromising the software's core mission.

Prepare repository documentation for:

- GitHub Sponsors.
- Donations.
- Feature sponsorship.
- Commercial support inquiries.
- Community contribution.

Do not invent payment URLs, sponsor accounts or company registration details.

Do not implement payment processing within the application.

The software should remain useful to users exercising their free license rights regardless of whether they contribute financially.

---

# 17. Initial Release Scope

The first milestone is **Pagivault v0.1 — Document Inspector & Accessibility Workbench**.

It must deliver a coherent, working vertical slice.

Required capabilities:

1. Open a real PDF.
2. Render its pages.
3. Navigate and zoom the document.
4. Inspect document properties.
5. Inspect underlying PDF objects.
6. Inspect the logical structure tree of tagged PDFs.
7. Synchronize supported structure selections with rendered page content.
8. Display supported accessibility findings with evidence.
9. Modify a small set of supported accessibility properties.
10. Reorder existing structure elements in explicitly supported cases.
11. Undo and redo supported modifications.
12. Export modifications to a separate PDF.
13. Reopen and verify the exported document.
14. Export a validation report.
15. Run automated tests.
16. Build a usable desktop application.
17. Document supported and unsupported document cases.

The following are not required for v0.1:

- Complete PDF/UA certification.
- Universal tagged PDF remediation.
- Automatic full-document tagging.
- AI-generated accessibility remediation.
- Cloud synchronization.
- User accounts.
- Subscription management.
- Enterprise fleet management.
- Complete PDF editing.
- Arbitrary low-level object editing.
- Full plugin marketplace.
- Mobile applications.
- Complete PDF repair.
- OCR of all scanned documents.

Do not sacrifice the correctness of the first milestone to implement secondary features.

---

# 18. Critical Feasibility Gate

Before investing heavily in the complete application, establish and test the fundamental technical proposition.

Demonstrate the following with a real tagged PDF:

1. Parse its structure tree.
2. Resolve a supported structure element.
3. Map that element to visible page content.
4. Render and highlight the content.
5. Modify a supported structure property.
6. Reorder supported existing structure elements.
7. Save the changes to a new PDF.
8. Reopen and verify those changes.
9. Confirm that unrelated content has not been unintentionally modified.
10. Evaluate the modified document using available relevant validators.

Create a documented technical feasibility report.

If the selected libraries cannot safely implement these operations:

- Investigate alternate libraries or hybrid implementations.
- Record the technical limitations.
- Avoid hiding failures behind UI simulations.
- Clearly distinguish feasible inspection capabilities from unproven remediation capabilities.

This gate is mandatory because visual structural remediation is the primary intended market differentiator.

---

# 19. Implementation Sequence

Execute in the following general order.

## Stage A: Foundation

- Inspect environment.
- Evaluate libraries.
- Resolve licensing considerations.
- Establish architecture.
- Create repository structure.
- Configure build and test infrastructure.
- Establish document fixtures.
- Implement the initial feasibility experiments.

## Stage B: Functional desktop application

- Implement document loading.
- Implement the PDF renderer.
- Establish the design system.
- Implement the application shell.
- Implement workspace management.
- Implement document navigation and inspection.

## Stage C: Structural intelligence

- Implement object inspection.
- Implement structure tree traversal.
- Implement marked-content resolution.
- Implement selection synchronization.
- Implement reading order visualization.

## Stage D: Accessibility validation

- Implement validation contracts.
- Implement verified initial rules.
- Implement findings UI.
- Implement reporting.
- Integrate supported external validation.

## Stage E: Safe remediation

- Implement reversible editing infrastructure.
- Implement supported property modifications.
- Implement supported structure reorder operations.
- Implement export and verification.
- Implement regression and preservation tests.

## Stage F: Release readiness

- Execute full test suite.
- Fix significant defects.
- Review security posture.
- Review accessibility of the application itself.
- Measure performance.
- Produce release artifacts where supported.
- Complete documentation.
- Produce an accurate implementation report.

Do not interpret the implementation sequence as permission to create nonfunctional features prematurely.

If the environment or available execution context prevents completion of all stages, prioritize a tested vertical slice and maintain precise continuation documentation.

---

# 20. Acceptance Criteria

The initial milestone is accepted only when:

- The application builds successfully.
- A real tagged PDF opens successfully.
- Pages render correctly.
- The structure tree is navigable.
- Supported tree elements map to real page content.
- The inspector displays authentic PDF properties.
- Validation findings are generated by implemented rules.
- Findings include evidence and limitations.
- Supported editing operations modify actual PDF structures.
- Undo and redo behave correctly.
- The original document is preserved.
- The exported PDF reopens successfully.
- Requested modifications survive export.
- Unrelated content preservation is evaluated.
- Tests exercise the critical workflows.
- Errors are handled without silent data loss.
- No mandatory paid APIs or cloud services are introduced.
- Documentation accurately describes the application's actual capabilities.

No placeholder UI, mocked validation, fabricated metadata or simulated successful editing may satisfy these criteria.

Development-only fixtures and demonstrations must be clearly identified as such.

---

# 21. Product Decision Discipline

Pagivault is being built as a sustainable source-available software product.

When making decisions, prioritize:

1. Real user value.
2. Document integrity.
3. Technical correctness.
4. User trust.
5. Accessibility.
6. Maintainability.
7. Professional user experience.
8. Organic discoverability.
9. Extensibility.
10. Sustainable development effort.

Do not mistake feature count for product quality.

Do not implement broad generic PDF utilities at the expense of the project's initial differentiation.

Do not assume that a feature is valuable merely because it is technically interesting.

Record important product assumptions that still require validation with actual users.

---

# 22. Final Execution Directive

Begin implementation now.

Do not respond only with a conceptual architecture or development proposal.

Inspect the repository and environment, conduct the dependency feasibility assessment, establish the project, implement the initial technical experiments and proceed through the highest-priority functional workflows.

Build Pagivault as a real application with real document processing, real validation and safe structural editing.

Use professional engineering judgment.

Maintain comprehensive documentation and tests as development proceeds.

At the conclusion of the execution session, provide:

1. Executive implementation summary.
2. Architecture and technology decisions.
3. Files and components created.
4. Functional workflows completed.
5. Build commands and results.
6. Test commands and actual results.
7. Screenshots if the environment permits.
8. Security and licensing considerations.
9. Current limitations.
10. Unresolved technical risks.
11. Acceptance criteria results.
12. Prioritized next implementation steps.

Do not invent implementation results.

The objective is to establish the strongest possible foundation for Pagivault to become a respected, trustworthy, extensible source-available PDF engineering platform.

**Pagivault — Documents, decoded.**

Proceed.
