# Contributing to Pagivault

The [Pagivault Source-Available License](LICENSE) permits private modifications under its terms. Read the [licensing guide](LICENSING.md) before distributing a modified build or incorporating Pagivault code into a product for distribution.

Build the standalone workbench with the Windows .NET Framework C# compiler and Windows SDK metadata. Package commands are in the [README](README.md). Keep additional dependencies out of the Windows release package. The Python reference workbench uses Python 3.14 with Tk and the pins in [requirements.txt](requirements.txt). Describe changes to supported PDFs, preservation checks or rules in the corresponding documentation.

Use generated or legally redistributable test documents. Record expected object relationships, provenance and any license exceptions. Re-run the gate for changes that affect structure editing, rendering or serialization. Document engine versions, observed outputs and failed cases. Avoid uploading private documents in bug reports.
