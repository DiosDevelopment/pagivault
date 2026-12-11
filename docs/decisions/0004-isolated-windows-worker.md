# ADR 0004 · Isolated PDF processing on Windows

Pagivault 1.0 runs user-supplied parsing, rendering, inspection, validation, content analysis and export verification in a Windows AppContainer with zero custom capabilities. The desktop and CLI still use first-party executables and Windows components only. [Windows AppContainer launch](https://learn.microsoft.com/en-us/windows/win32/secauthz/implementing-an-appcontainer) · [Handle allowlists](https://learn.microsoft.com/en-us/windows/win32/procthread/creating-processes)

The broker sends input bytes and a bounded operation description through anonymous pipes. The worker verifies its AppContainer token and job membership before reading those bytes. Raster responses contain dimensions and raw ARGB pixels. The broker validates dimensions, array lengths and overlay bounds before copying pixels to the viewport. It constructs HTML reports from typed findings and escapes their contents.

The worker may prepare and verify a PDF output. Only the broker can publish to the user-selected destination. It requires the original bytes as an exact prefix, stages the new bytes next to the destination, checks the staged bytes and refuses an existing file. No application code launches attachments or PDF actions. The bounded local classifier uses the same worker.

An ephemeral worker per operation bounds the lifetime of parser state and allows cancellation by ending the job. The UI uses a combined display request for rasterization and overlays to avoid a second worker launch per page. Maximum input is 64 MiB per document, maximum raster is 16 million pixels, and the job limits memory and CPU. Clear bounds and errors preserve responsiveness where support ends. There is no unsandboxed fallback.

The probe tests denied access to an unrelated file and local TCP listener, and tests successful rendering in the same profile. Testing intentionally avoids a firewall exemption or a privileged worker token. Test-only isolation probes and synthetic fixture generators operate separately from normal document commands.
