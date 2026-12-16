# Architecture

## Standalone Windows distribution

The active distribution path is `src/Pagivault.Windows`. It uses C# and Windows Forms on the Windows-provided .NET Framework, and Windows.Data.Pdf for rasterization. Pagivault owns classic and stream cross-reference parsing, object and tag inspection, marked-rectangle mapping, the edit journal, and incremental structural edits. The CLI and desktop share parser, validation, report and privacy modules. The local classifier reads supported marked text and runs on demand with first-party training examples. The ZIP contains both first-party executables and the Pagivault Source-Available License. [Standalone distribution decision](docs/decisions/0003-windows-standalone.md)

At runtime the desktop and CLI act as brokers. Document processing is in a separate AppContainer and Job Object, with bounded IPC, cancellation and broker-controlled output. The installer uses Windows Installer standard actions and carries the same first-party payload as the portable package. See [ADR 0004](docs/decisions/0004-isolated-windows-worker.md).

The isolated worker evaluates a local review profile against the same built-in findings as ordinary validation. The broker sends the selected JSON as text and receives structured findings, exclusions and provenance. Each open document holds at most one ordinary report and one profiled report for the current draft in memory. The profiled report key includes the rule-set version and a digest of the profile text. A successful edit, undo or redo clears both entries.

Tagged structure operations use the shared edit journal and incremental publication path. Table span checks use a bounded logical grid. Header associations resolve byte-string IDs through the name tree. A page ParentTree repair requires a unique supported marked-content sequence and exclusive key ownership. Save verifies the reopened object relationships and compares page rasters.

## Python reference implementation

Pagivault implements the initial vertical slice in Python with a local Tk desktop shell. The Windows host provided Python 3.14 and Tk 8.6 with no .NET SDK. This choice keeps the feasibility work executable on the available host. A future application shell can replace Tk independently of document workflow decisions. See [ADR 0001](docs/decisions/0001-pdf-engines.md).

| Component | Responsibility |
| --- | --- |
| `pagivault.app` | Desktop controls, file dialogs, document selection state, and viewport overlays |
| `pagivault.document` | Session lifetime, object display, reversible edits, and verified publication |
| `pagivault.structure` | Logical structure, role resolution, page inheritance and ParentTree checks |
| `pagivault.rendering` | PDFium rasterization and page-to-bitmap coordinate conversion |
| `pagivault.validation` | Scoped accessibility checks and report data |
| `tests` and `scripts` | Generated corpus, integration tests, feasibility gate and archive build |

The UI owns Tk widgets and transfers work to a single worker thread. All document handles stay on that thread. Detached snapshots carry properties, tags and findings back to the UI. PDFium renders only the visible page during ordinary use. During export the worker compares each original and output page in turn. Esc discards a pending viewer render once a native call returns and requests export cancellation between pages.

Both engines open the same byte snapshot. The PDFium source remains stable while qpdf's in-memory graph tracks edits. Supported changes update a specific dictionary key and record reversible before and after values. Sibling reordering changes only the parent's `/K`; it retains the children's `/P`, page contents and ParentTree associations. An independent verifier reopens the candidate using both engines, compares the reachable graph including raw stream payload hashes, and compares RGB rasters at 1×. Object numbers, xref layout, stream lengths and an updated instance ID can vary across the full rewrite. Existing permanent IDs are compared. The final output appears at a new destination only after verification.

The desktop application, tests and gate call the same Python document code. Workspaces, an alternate processing engine, richer validation and process isolation can build on the existing module boundaries.
