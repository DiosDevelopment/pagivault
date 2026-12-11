# Security and privacy

The standalone Windows application processes PDFs in a separate AppContainer with zero granted capabilities. It also assigns each worker to a Job Object with a one-process limit, a 768 MiB commit limit and a 75-second CPU limit. The caller enforces a 60-second deadline. Escape in the desktop and Ctrl+C in the CLI cancel active worker requests. A failure to establish the required process restrictions stops the operation. Windows enforces the containment rules. Local system policies and OS security updates remain part of that boundary.

The desktop and CLI brokers read user-selected input bytes and send bounded requests over an allowlist of inherited pipes. They retain document paths, report destinations and output publication authority. The worker does not receive document or output paths during normal processing. The desktop accepts bounded raw pixels and typed overlay data from the worker. Reports use escaped text and static markup constructed by the broker. Worker launch uses an AppContainer profile created in the user account and a temporary copy of the executable. Normal close removes the copy. Forced broker termination may leave a temporary executable without document bytes.

Encrypted PDFs and hybrid cross-references are rejected. Incremental export and EOF repair preserve original bytes and refuse to replace files. Incremental edits retain previous PDF revisions. Privacy inspection scans reachable objects without extracting attachments or invoking PDF actions. Suggestions are local and require user review before editing.

Recent paths are off by default and can be cleared from File → Recent documents. If enabled, a bounded list of paths is stored in the current user's Pagivault local application-data folder. There is no telemetry.

A successful probe establishes the tested boundary on that Windows host. It does not certify the native Windows parser against all attacks.

## Python reference workbench

File opening, rendering, inspection, edits and exports run locally. Pagivault does not initialize PDFium's interactive form environment, run document JavaScript, follow document links, extract files, or use network services. It does not write diagnostic logs or persist entered passwords. Managed and native memory may temporarily retain password data.

The early workbench loads untrusted PDF parsers in its own process. The worker thread protects UI responsiveness only. Use it with trusted documents while process isolation, native resource limits, hostile-input testing and dependency advisory automation are pending.

Initial bounds include a configurable source byte budget and raster pixel budget in the core, capped structure traversal and bounded object previews. The object viewer displays stream dictionaries without decoding payloads. Native parser internals and compressed stream expansion during rendering remain resource risks. Esc cannot interrupt the active native render call.

Encryption requires owner authentication for inspection. Editing rejects encrypted documents, forms, detected or suspected signatures, and reported structure inconsistencies. Export refuses to replace any existing destination. It uses a temporary sibling file, validates the result and compares page renders before publishing. An abnormal process exit can leave the temporary file. Output destination permissions and OS storage protections also apply to that temporary file.

Report security issues privately to the project maintainer through the private security reporting channel associated with the repository when available. Avoid including private PDFs or credentials in public issues. There is no published security contact yet.
