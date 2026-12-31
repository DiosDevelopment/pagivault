using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pagivault.Windows
{
    internal static class Cli
    {
        internal static bool Handles(string command)
        {
            return new[] { "inspect", "image-info", "pdf-image-dpi", "chapters", "add-chapter", "structure", "validate", "batch", "diff", "privacy", "diagnose", "repair-eof", "suggest", "export", "mark",
                "text-areas", "replace-text", "ocr-text", "replace-ocr-text", "make-ocr-copy", "searchable-ocr", "auto-tag-preview", "auto-tag", "objects", "object",
                "compare-findings", "set-heading-level", "set-tag-role", "replace-tag-roles", "set-header-scope", "table-grid", "set-cell-span", "parent-tree", "form-owners", "annotation-owners", "marked-content", "repair-parent-owner", "repair-form-owner", "repair-annotation-owner",
                "move-tag", "reparent-tag", "split-tag-section", "merge-tag-sections", "wrap-tag", "unwrap-tag", "remove-empty-tag", "set-cell-headers", "set-heading-levels", "orphan-tags", "tag-associated-files", "tag-attributes", "tag-role-map", "associate-link-annotation", "move-link-annotation",
                "set-link-alt", "set-link-description", "annotation-order", "set-tab-order", "move-annotation-tab", "form-accessibility", "repair-widget-association", "find-tag-type", "validate-profile", "semantic-preview", "speech-preview", "tagged-order-page", "compare-reading-order", "document-reading-order", "export-semantic-html", "export-table", "--help" }.Contains(command);
        }

        internal static string Json(object value)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 24 * 1024 * 1024, RecursionLimit = 160 };
            return serializer.Serialize(value);
        }

        internal static void Help()
        {
            Console.WriteLine("Usage: Pagivault-Cli inspect|structure|validate <file.pdf>");
            Console.WriteLine("       Pagivault-Cli objects <file.pdf> [index-page]");
            Console.WriteLine("       Pagivault-Cli object <file.pdf> <object-number> [generation]");
            Console.WriteLine("       Pagivault-Cli set-heading-level <file.pdf> <new.pdf> <object-number> <level> [generation]");
            Console.WriteLine("       Pagivault-Cli set-tag-role <file.pdf> <new.pdf> <tag[:generation]> <role>");
            Console.WriteLine("       Pagivault-Cli replace-tag-roles <file.pdf> <new.pdf> <authored-role> <new-role>");
            Console.WriteLine("       Pagivault-Cli set-heading-levels <file.pdf> <new.pdf> <level> <heading-list>");
            Console.WriteLine("       Pagivault-Cli set-header-scope <file.pdf> <new.pdf> <object-number> Row|Column|Both [generation]");
            Console.WriteLine("       Pagivault-Cli table-grid <file.pdf> <table-number> [generation]");
            Console.WriteLine("       Pagivault-Cli export-table <file.pdf> <new.csv|new.xlsx> <table-number> [generation]");
            Console.WriteLine("       Pagivault-Cli parent-tree <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli form-owners <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli annotation-owners <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli form-accessibility <file.pdf>");
            Console.WriteLine("       Pagivault-Cli repair-widget-association <file.pdf> <new.pdf> <form-tag[:generation]> <widget[:generation]>");
            Console.WriteLine("       Pagivault-Cli annotation-order <file.pdf> <page> [S|R|C|A|W]");
            Console.WriteLine("       Pagivault-Cli set-tab-order <file.pdf> <new.pdf> <page> S|R|C|A|W");
            Console.WriteLine("       Pagivault-Cli move-annotation-tab <file.pdf> <new.pdf> <page> <annotation[:generation]> before|after <sibling[:generation]>");
            Console.WriteLine("       Pagivault-Cli marked-content <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli orphan-tags <file.pdf>");
            Console.WriteLine("       Pagivault-Cli tag-associated-files <file.pdf> <tag-number> [generation]");
            Console.WriteLine("       Pagivault-Cli tag-attributes <file.pdf> <tag-number> [generation]");
            Console.WriteLine("       Pagivault-Cli tag-role-map <file.pdf> <tag-number> [generation]");
            Console.WriteLine("       Pagivault-Cli find-tag-type <file.pdf> <type-or-role>");
            Console.WriteLine("       Pagivault-Cli repair-parent-owner <file.pdf> <new.pdf> <tag-number> [generation]");
            Console.WriteLine("       Pagivault-Cli repair-form-owner <file.pdf> <new.pdf> <tag[:generation]> [<form[:generation]> <mcid>]");
            Console.WriteLine("       Pagivault-Cli repair-annotation-owner <file.pdf> <new.pdf> <tag[:generation]> [<annotation[:generation]>]");
            Console.WriteLine("       Pagivault-Cli associate-link-annotation|move-link-annotation <file.pdf> <new.pdf> <link-tag[:generation]> <annotation[:generation]>");
            Console.WriteLine("       Pagivault-Cli set-link-alt <file.pdf> <new.pdf> <link-tag[:generation]> <text>");
            Console.WriteLine("       Pagivault-Cli set-link-description <file.pdf> <new.pdf> <link-tag[:generation]> <annotation[:generation]> <text>");
            Console.WriteLine("       Pagivault-Cli move-tag <file.pdf> <new.pdf> <tag-number> before|after <sibling-number> [tag-generation] [sibling-generation]");
            Console.WriteLine("       Pagivault-Cli reparent-tag <file.pdf> <new.pdf> <tag-number> <parent-number> [tag-generation] [parent-generation]");
            Console.WriteLine("       Pagivault-Cli split-tag-section <file.pdf> <new.pdf> <section[:generation]> <first-moved-child[:generation]>");
            Console.WriteLine("       Pagivault-Cli merge-tag-sections <file.pdf> <new.pdf> <section[:generation]> <following-section[:generation]>");
            Console.WriteLine("       Pagivault-Cli wrap-tag <file.pdf> <new.pdf> <tag-number> Sect|Div [generation]");
            Console.WriteLine("       Pagivault-Cli unwrap-tag <file.pdf> <new.pdf> <container-number> [generation]");
            Console.WriteLine("       Pagivault-Cli remove-empty-tag <file.pdf> <new.pdf> <container-number> [generation]");
            Console.WriteLine("       Pagivault-Cli set-cell-span <file.pdf> <new.pdf> <cell-number> <rows> <columns> [generation]");
            Console.WriteLine("       Pagivault-Cli set-cell-headers <file.pdf> <new.pdf> <cell-number> <header-list> [generation]");
            Console.WriteLine("       Pagivault-Cli batch <directory>");
            Console.WriteLine("       Pagivault-Cli diff <before.pdf> <after.pdf> [--visual]");
            Console.WriteLine("       Pagivault-Cli compare-findings <baseline.pdf> <current.pdf>");
            Console.WriteLine("       Findings comparison exits 1 when a Review finding is introduced.");
            Console.WriteLine("       Pagivault-Cli privacy|diagnose <file.pdf>");
            Console.WriteLine("       Pagivault-Cli repair-eof <file.pdf> <new-file.pdf>");
            Console.WriteLine("       Pagivault-Cli suggest <file.pdf>");
            Console.WriteLine("       Pagivault-Cli validate <file.pdf> --output <report.json|report.md|report.html>");
            Console.WriteLine("       Pagivault-Cli validate-profile <file.pdf> <policy.json>");
            Console.WriteLine("       Pagivault-Cli semantic-preview <file.pdf>");
            Console.WriteLine("       Pagivault-Cli speech-preview <file.pdf> [page]");
            Console.WriteLine("       Pagivault-Cli export-semantic-html <file.pdf> <new.html>");
            Console.WriteLine("       Pagivault-Cli tagged-order-page <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli compare-reading-order <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli document-reading-order <file.pdf>");
            Console.WriteLine("       Pagivault-Cli export <file.pdf> <new.png|jpg|txt|html|docx> [--page N]");
            Console.WriteLine("       Pagivault-Cli mark <file.pdf> <new.pdf> --page N --note X Y \"text\" | --box X Y WIDTH HEIGHT");
            Console.WriteLine("       Mark coordinates are percentages from the top-left of the page.");
            Console.WriteLine("       Pagivault-Cli text-areas <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli image-info <image-file>");
            Console.WriteLine("       Pagivault-Cli pdf-image-dpi <file.pdf> [<page>|--all]");
            Console.WriteLine("       Pagivault-Cli chapters <file.pdf>");
            Console.WriteLine("       Pagivault-Cli add-chapter <file.pdf> <new.pdf> <page> \"chapter title\"");
            Console.WriteLine("       Pagivault-Cli ocr-text <file.pdf> <page> [--region X Y W H] [--output <new.txt>]");
            Console.WriteLine("       Pagivault-Cli replace-ocr-text <file.pdf> <new.pdf> <page> <ocr-line-id> \"replacement\"");
            Console.WriteLine("       Pagivault-Cli make-ocr-copy <file.pdf> <new.pdf>");
            Console.WriteLine("       Pagivault-Cli auto-tag-preview <file.pdf> [--review <plan.json>]");
            Console.WriteLine("       Pagivault-Cli auto-tag <file.pdf> <new.pdf> <approval-from-preview> [--review <plan.json>]");
            Console.WriteLine("       Pagivault-Cli searchable-ocr <file.pdf> <new.pdf> [--page N [--region X Y W H]]");
            Console.WriteLine("       OCR region coordinates are percentages of the displayed page from the top left.");
            Console.WriteLine("       Pagivault-Cli replace-text <file.pdf> <new.pdf> <page> <area-id> \"replacement\"");
            Console.WriteLine("Exit 0: checks complete, no review findings or differences in scope");
            Console.WriteLine("Exit 1: review findings or differences | 2: usage, I/O or document error");
        }

        internal static async Task<int> Run(string[] args)
        {
            using (var cancellation = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler abort = (sender, input) => { input.Cancel = true; cancellation.Cancel(); };
                Console.CancelKeyPress += abort;
                try { return await Run(args, cancellation.Token); }
                finally { Console.CancelKeyPress -= abort; }
            }
        }

        private static async Task<int> Run(string[] args, CancellationToken cancellation)
        {
            try
            {
                if (args.Length == 0 || (args.Length == 1 && args[0] == "--help")) { Help(); return 0; }
                switch (args[0])
                {
                    case "objects":
                        if (args.Length < 2 || args.Length > 3) break;
                        var index = new WorkerRequest { Page = args.Length == 3 ? ReadPage(args[2]) : 0 };
                        Console.WriteLine(WorkerWire.Text(await WorkerWire.Data("objects", index, ReadBytes(args[1]), cancellation)));
                        return 0;
                    case "parent-tree":
                        if (args.Length != 3) break;
                        var parentTreePage = new WorkerRequest { Page = ReadPage(args[2]) };
                        Console.WriteLine(WorkerWire.Text(await WorkerWire.Data("parent-tree", parentTreePage, ReadBytes(args[1]), cancellation)));
                        return 0;
                    case "form-owners":
                        if (args.Length != 3) break;
                        var formOwners = await WorkerWire.Request<FormOwnerReport>("form-owners",
                            new WorkerRequest { Page = ReadPage(args[2]) }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(formOwners));
                        return formOwners.Complete && formOwners.Forms.All(form => (form.KeyStatus == "owner-array" || form.KeyStatus == "object-owner") &&
                            form.Associations.All(item => item.OwnerStatus == "matched" && (item.ContentStatus == "sequence-present" || item.ContentStatus == "form-invoked"))) ? 0 : 1;
                    case "annotation-owners":
                        if (args.Length != 3) break;
                        var annotationOwners = await WorkerWire.Request<AnnotationOwnerReport>("annotation-owners",
                            new WorkerRequest { Page = ReadPage(args[2]) }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(annotationOwners));
                        return annotationOwners.Review ? 1 : 0;
                    case "form-accessibility":
                        if (args.Length != 2) break;
                        var formReport = await WorkerWire.Request<FormAccessibilityReport>("form-accessibility", null, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(formReport));
                        return formReport.Review ? 1 : 0;
                    case "repair-widget-association":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var widgetTag = ClassicPdf.ParseReferences(args[3], 1).Single();
                        var widgetRef = ClassicPdf.ParseReferences(args[4], 1).Single();
                        await SaveStructureEdit(args[1], args[2], new WorkerEdit { Kind = args[0], Number = widgetTag.Number,
                            Generation = widgetTag.Generation, TargetNumber = widgetRef.Number, TargetGeneration = widgetRef.Generation }, cancellation);
                        Console.WriteLine(Json(new { status = "verified", tag = DocumentAnalysis.ObjectLabel(widgetTag), widget = DocumentAnalysis.ObjectLabel(widgetRef) }));
                        return 0;
                    case "annotation-order":
                        if (args.Length < 3 || args.Length > 4) break;
                        var order = await WorkerWire.Request<AnnotationTabOrderReport>("annotation-order",
                            new WorkerRequest { Page = ReadPage(args[2]), Format = args.Length == 4 ? args[3].ToUpperInvariant() : null },
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(order));
                        return order.OrderKnown ? 0 : 1;
                    case "set-tab-order":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var tabOrderEdit = new WorkerEdit { Kind = "set-tab-order", Page = ReadPage(args[3]), Value = args[4].ToUpperInvariant() };
                        await SaveStructureEdit(args[1], args[2], tabOrderEdit, cancellation);
                        Console.WriteLine(Json(new { status = "verified", page = tabOrderEdit.Page + 1, mode = tabOrderEdit.Value }));
                        return 0;
                    case "move-annotation-tab":
                        if (args.Length != 7 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var tabAnnotation = ClassicPdf.ParseReferences(args[4], 1).Single();
                        var tabSibling = ClassicPdf.ParseReferences(args[6], 1).Single();
                        var tabMove = new WorkerEdit { Kind = "move-annotation-tab", Page = ReadPage(args[3]), Value = args[5],
                            Number = tabAnnotation.Number, Generation = tabAnnotation.Generation, TargetNumber = tabSibling.Number,
                            TargetGeneration = tabSibling.Generation };
                        await SaveStructureEdit(args[1], args[2], tabMove, cancellation);
                        Console.WriteLine(Json(new { status = "verified", page = tabMove.Page + 1, annotation = DocumentAnalysis.ObjectLabel(tabAnnotation) }));
                        return 0;
                    case "marked-content":
                        if (args.Length != 3) break;
                        var markedContent = await WorkerWire.Request<MarkedContentReport>("marked-content",
                            new WorkerRequest { Page = ReadPage(args[2]) }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(markedContent));
                        return markedContent.Complete && markedContent.Findings.Length == 0 ? 0 : 1;
                    case "object":
                    case "table-grid":
                        if (args.Length < 3 || args.Length > 4) break;
                        var selected = new WorkerRequest { Number = ReadObjectNumber(args[2]),
                            Generation = args.Length == 4 ? ReadGeneration(args[3]) : 0 };
                        string inspection = args[0] == "object" ? "object-json" : "table-grid";
                        Console.WriteLine(WorkerWire.Text(await WorkerWire.Data(inspection, selected, ReadBytes(args[1]), cancellation)));
                        return 0;
                    case "replace-tag-roles":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        await SaveStructureEdit(args[1], args[2],
                            new WorkerEdit { Kind = "replace-tag-roles", FromRole = args[3], Value = args[4] }, cancellation);
                        Console.WriteLine(Json(new { status = "verified", fromRole = args[3], role = args[4] }));
                        return 0;
                    case "set-tag-role":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var roleTag = ClassicPdf.ParseReferences(args[3], 1).Single();
                        await SaveStructureEdit(args[1], args[2], new WorkerEdit { Kind = "set-tag-role", Number = roleTag.Number,
                            Generation = roleTag.Generation, Value = args[4] }, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = roleTag.Number, generation = roleTag.Generation, role = args[4] }));
                        return 0;
                    case "set-heading-level":
                    case "set-header-scope":
                        if (args.Length < 5 || args.Length > 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        bool headingEdit = args[0] == "set-heading-level";
                        int level = 0;
                        if (headingEdit && (!int.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out level) || level < 1 || level > 6))
                            throw new InvalidDataException("Choose a heading level from 1 to 6.");
                        var structureEdit = new WorkerEdit { Kind = headingEdit ? "heading-level" : "header-scope",
                            Number = ReadObjectNumber(args[3]), Generation = args.Length == 6 ? ReadGeneration(args[5]) : 0,
                            Step = level, Value = headingEdit ? null : args[4] };
                        await SaveStructureEdit(args[1], args[2], structureEdit, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = structureEdit.Number, generation = structureEdit.Generation,
                            level = headingEdit ? (int?)level : null, scope = structureEdit.Value }));
                        return 0;
                    case "set-heading-levels":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        int bulkLevel;
                        if (!int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out bulkLevel) || bulkLevel < 1 || bulkLevel > 6)
                            throw new InvalidDataException("Choose a heading level from 1 to 6.");
                        var bulkHeadings = new WorkerEdit { Kind = "heading-batch", Step = bulkLevel, Value = args[4] };
                        await SaveStructureEdit(args[1], args[2], bulkHeadings, cancellation);
                        Console.WriteLine(Json(new { status = "verified", level = bulkLevel }));
                        return 0;
                    case "set-cell-span":
                        if (args.Length < 6 || args.Length > 7 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var span = new WorkerEdit { Kind = "cell-span", Number = ReadObjectNumber(args[3]),
                            RowSpan = ReadPage(args[4]) + 1, ColSpan = ReadPage(args[5]) + 1,
                            Generation = args.Length == 7 ? ReadGeneration(args[6]) : 0 };
                        await SaveStructureEdit(args[1], args[2], span, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = span.Number, generation = span.Generation,
                            rowSpan = span.RowSpan, colSpan = span.ColSpan }));
                        return 0;
                    case "set-link-alt":
                    case "set-link-description":
                        bool editAnnotation = args[0] == "set-link-description";
                        if (args.Length != (editAnnotation ? 6 : 5) || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var descriptionTag = ClassicPdf.ParseReferences(args[3], 1).Single();
                        var descriptionAnnotation = editAnnotation ? ClassicPdf.ParseReferences(args[4], 1).Single() : null;
                        await SaveStructureEdit(args[1], args[2], new WorkerEdit { Kind = args[0], Number = descriptionTag.Number,
                            Generation = descriptionTag.Generation, TargetNumber = editAnnotation ? descriptionAnnotation.Number : 0,
                            TargetGeneration = editAnnotation ? descriptionAnnotation.Generation : 0, Value = args[args.Length - 1] }, cancellation);
                        Console.WriteLine(Json(new { status = "verified", field = editAnnotation ? "Contents" : "Alt" }));
                        return 0;
                    case "associate-link-annotation":
                    case "move-link-annotation":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var linkTag = ClassicPdf.ParseReferences(args[3], 1).Single();
                        var linkAnnotation = ClassicPdf.ParseReferences(args[4], 1).Single();
                        await SaveStructureEdit(args[1], args[2], new WorkerEdit { Kind = args[0], Number = linkTag.Number,
                            Generation = linkTag.Generation, TargetNumber = linkAnnotation.Number, TargetGeneration = linkAnnotation.Generation }, cancellation);
                        Console.WriteLine(Json(new { status = "verified", tag = DocumentAnalysis.ObjectLabel(linkTag), annotation = DocumentAnalysis.ObjectLabel(linkAnnotation) }));
                        return 0;
                    case "repair-annotation-owner":
                        if ((args.Length != 4 && args.Length != 5) ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var annotationTag = ClassicPdf.ParseReferences(args[3], 1).Single();
                        var annotationTarget = args.Length == 5 ? ClassicPdf.ParseReferences(args[4], 1).Single() : null;
                        var annotationRepair = new WorkerEdit { Kind = "repair-annotation-owner", Number = annotationTag.Number,
                            Generation = annotationTag.Generation, TargetNumber = annotationTarget == null ? 0 : annotationTarget.Number,
                            TargetGeneration = annotationTarget == null ? 0 : annotationTarget.Generation };
                        await SaveStructureEdit(args[1], args[2], annotationRepair, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = annotationRepair.Number, generation = annotationRepair.Generation }));
                        return 0;
                    case "repair-form-owner":
                        if ((args.Length != 4 && args.Length != 6) ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var formTag = ClassicPdf.ParseReferences(args[3], 1).Single();
                        var formRepair = new WorkerEdit { Kind = "repair-form-owner", Number = formTag.Number, Generation = formTag.Generation };
                        if (args.Length == 6) SetFormRepairTarget(formRepair, args[4], args[5]);
                        await SaveStructureEdit(args[1], args[2], formRepair, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = formRepair.Number, generation = formRepair.Generation }));
                        return 0;
                    case "repair-parent-owner":
                    case "unwrap-tag":
                    case "remove-empty-tag":
                        if (args.Length < 4 || args.Length > 5 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        string kind = args[0];
                        if (kind == "unwrap-tag") kind = "unwrap-container";
                        if (kind == "remove-empty-tag") kind = "remove-empty-container";
                        var parentOwner = new WorkerEdit { Kind = kind,
                            Number = ReadObjectNumber(args[3]),
                            Generation = args.Length == 5 ? ReadGeneration(args[4]) : 0 };
                        await SaveStructureEdit(args[1], args[2], parentOwner, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = parentOwner.Number, generation = parentOwner.Generation }));
                        return 0;
                    case "move-tag":
                        if (args.Length < 6 || args.Length > 8 || (args[4] != "before" && args[4] != "after") ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var reordered = new WorkerEdit { Kind = "move-" + args[4], Number = ReadObjectNumber(args[3]),
                            TargetNumber = ReadObjectNumber(args[5]), Generation = args.Length >= 7 ? ReadGeneration(args[6]) : 0,
                            TargetGeneration = args.Length == 8 ? ReadGeneration(args[7]) : 0 };
                        await SaveStructureEdit(args[1], args[2], reordered, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = reordered.Number, generation = reordered.Generation,
                            sibling = reordered.TargetNumber, siblingGeneration = reordered.TargetGeneration, position = args[4] }));
                        return 0;
                    case "reparent-tag":
                        if (args.Length < 5 || args.Length > 7 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var relocation = new WorkerEdit { Kind = "reparent-leaf", Number = ReadObjectNumber(args[3]),
                            TargetNumber = ReadObjectNumber(args[4]), Generation = args.Length >= 6 ? ReadGeneration(args[5]) : 0,
                            TargetGeneration = args.Length == 7 ? ReadGeneration(args[6]) : 0 };
                        await SaveStructureEdit(args[1], args[2], relocation, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = relocation.Number, generation = relocation.Generation,
                            parent = relocation.TargetNumber, parentGeneration = relocation.TargetGeneration }));
                        return 0;
                    case "split-tag-section":
                    case "merge-tag-sections":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var firstSection = ClassicPdf.ParseReferences(args[3], 1).Single();
                        var boundary = ClassicPdf.ParseReferences(args[4], 1).Single();
                        var sectionEdit = new WorkerEdit {
                            Kind = args[0] == "split-tag-section" ? "split-section" : "merge-sections",
                            Number = firstSection.Number, Generation = firstSection.Generation,
                            TargetNumber = boundary.Number, TargetGeneration = boundary.Generation
                        };
                        await SaveStructureEdit(args[1], args[2], sectionEdit, cancellation);
                        Console.WriteLine(Json(new { status = "verified", section = sectionEdit.Number, generation = sectionEdit.Generation }));
                        return 0;
                    case "wrap-tag":
                        if (args.Length < 5 || args.Length > 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var grouping = new WorkerEdit { Kind = "wrap-leaf", Number = ReadObjectNumber(args[3]),
                            Value = args[4], Generation = args.Length == 6 ? ReadGeneration(args[5]) : 0 };
                        await SaveStructureEdit(args[1], args[2], grouping, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = grouping.Number, generation = grouping.Generation, role = grouping.Value }));
                        return 0;
                    case "set-cell-headers":
                        if (args.Length < 5 || args.Length > 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var headers = new WorkerEdit { Kind = "cell-headers", Number = ReadObjectNumber(args[3]),
                            Value = args[4], Generation = args.Length == 6 ? ReadGeneration(args[5]) : 0 };
                        await SaveStructureEdit(args[1], args[2], headers, cancellation);
                        Console.WriteLine(Json(new { status = "verified", number = headers.Number, generation = headers.Generation }));
                        return 0;
                    case "inspect":
                    case "structure":
                    case "suggest":
                    case "image-info":
                    case "chapters":
                        if (args.Length != 2) break;
                        Console.WriteLine(WorkerWire.Text(await WorkerWire.Data(args[0], null, ReadBytes(args[1]), cancellation)));
                        return 0;
                    case "add-chapter":
                        if (args.Length != 5 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        int chapterPage = ReadPage(args[3]);
                        await SaveStructureEdit(args[1], args[2], new WorkerEdit { Kind = "add-chapter", Page = chapterPage,
                            Value = args[4] }, cancellation);
                        Console.WriteLine(Json(new { status = "verified", page = chapterPage + 1, file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "pdf-image-dpi":
                        if (args.Length == 2 || (args.Length == 3 && args[2] == "--all"))
                        {
                            var inventory = await WorkerWire.Request<PdfDocumentImageDpiReport>("pdf-document-image-dpi", null,
                                ReadBytes(args[1]), null, cancellation);
                            Console.WriteLine(Json(inventory));
                            return inventory.Complete ? 0 : 1;
                        }
                        if (args.Length != 3) break;
                        var dpi = await WorkerWire.Request<PdfImageDpiReport>("pdf-image-dpi", new WorkerRequest { Page = ReadPage(args[2]) },
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(dpi));
                        return dpi.Complete ? 0 : 1;
                    case "orphan-tags":
                        if (args.Length != 2) break;
                        var orphans = await WorkerWire.Request<OrphanTagReport>("orphan-tags", null, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(orphans));
                        return orphans.Tags.Length > 0 || orphans.UnreadableObjects > 0 ? 1 : 0;
                    case "tag-role-map":
                        if (args.Length < 3 || args.Length > 4) break;
                        var tagRoleMap = await WorkerWire.Request<TagRoleMapReport>("tag-role-map",
                            new WorkerRequest { Number = ReadObjectNumber(args[2]), Generation = args.Length == 4 ? ReadGeneration(args[3]) : 0 },
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(tagRoleMap));
                        return tagRoleMap.Complete ? 0 : 1;
                    case "tag-attributes":
                        if (args.Length < 3 || args.Length > 4) break;
                        var tagAttributes = await WorkerWire.Request<StructureAttributeReport>("tag-attributes",
                            new WorkerRequest { Number = ReadObjectNumber(args[2]), Generation = args.Length == 4 ? ReadGeneration(args[3]) : 0 },
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(tagAttributes));
                        return tagAttributes.Complete ? 0 : 1;
                    case "tag-associated-files":
                        if (args.Length < 3 || args.Length > 4) break;
                        var associatedFiles = await WorkerWire.Request<AssociatedFileReport>("tag-associated-files",
                            new WorkerRequest { Number = ReadObjectNumber(args[2]), Generation = args.Length == 4 ? ReadGeneration(args[3]) : 0 },
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(associatedFiles));
                        return associatedFiles.Complete ? 0 : 1;
                    case "find-tag-type":
                        if (args.Length != 3) break;
                        Console.WriteLine(WorkerWire.Text(await WorkerWire.Data("find-tag-type", new WorkerRequest { Format = args[2] },
                            ReadBytes(args[1]), cancellation)));
                        return 0;
                    case "tagged-order-page":
                        if (args.Length != 3) break;
                        var pageOrder = await WorkerWire.Request<TaggedPageOrder>("tagged-order-regions",
                            new WorkerRequest { Page = ReadPage(args[2]) }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(pageOrder));
                        return 0;
                    case "document-reading-order":
                        if (args.Length != 2) break;
                        var documentOrder = await WorkerWire.Request<DocumentReadingOrder>("document-reading-order",
                            new WorkerRequest(), ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(documentOrder));
                        return documentOrder.Truncated ? 1 : 0;
                    case "compare-reading-order":
                        if (args.Length != 3) break;
                        var orderComparison = await WorkerWire.Request<ReadingOrderComparison>("compare-reading-order",
                            new WorkerRequest { Page = ReadPage(args[2]) }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(orderComparison));
                        return orderComparison.Truncated || !orderComparison.ContentOrderAvailable || orderComparison.ContentOrderDiffers ||
                            orderComparison.Rows.Length == 0 || orderComparison.Rows.Any(row => row.VisualInversions != 0 || !row.Visual.HasValue ||
                                !row.Content.HasValue) ? 1 : 0;
                    case "speech-preview":
                        if (args.Length != 2 && args.Length != 3) break;
                        var speech = await WorkerWire.Request<SpeechPreviewData>("speech-preview",
                            new WorkerRequest { Page = args.Length == 3 ? ReadPage(args[2]) : -1 }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(speech));
                        return speech.Truncated || string.IsNullOrWhiteSpace(speech.Text) ? 1 : 0;
                    case "semantic-preview":
                    case "export-semantic-html":
                        bool semanticExport = args[0] == "export-semantic-html";
                        if (args.Length != (semanticExport ? 3 : 2)) break;
                        var semantic = await WorkerWire.Request<SemanticPreviewData>("semantic-preview", null, ReadBytes(args[1]), null, cancellation);
                        if (semanticExport)
                        {
                            await SemanticPreview.Save(args[2], semantic, cancellation);
                            Console.WriteLine(Json(new { status = "exported", file = Path.GetFileName(args[2]), notes = semantic.Notes }));
                        }
                        else Console.WriteLine(Json(new { readingOrder = semantic.ReadingOrder, notes = semantic.Notes, scope = SemanticPreview.Notice }));
                        return 0;
                    case "export-table":
                        if (args.Length < 4 || args.Length > 5) break;
                        var tableExport = await WorkerWire.Request<TableExportData>("export-table", new WorkerRequest {
                            Number = ReadObjectNumber(args[3]), Generation = args.Length == 5 ? ReadGeneration(args[4]) : 0 },
                            ReadBytes(args[1]), null, cancellation);
                        await TableExport.Save(args[2], tableExport, cancellation);
                        Console.WriteLine(Json(new { status = "exported", rows = tableExport.Rows, columns = tableExport.Columns,
                            nestedTablesOmitted = tableExport.NestedTablesOmitted }));
                        return 0;
                    case "validate":
                        if (args.Length != 2 && (args.Length != 4 || args[2] != "--output")) break;
                        if (args.Length == 4)
                        {
                            var report = await WorkerWire.Request<ReportData>("report-data", null, ReadBytes(args[1]), null, cancellation);
                            Reports.Write(args[3], Reports.Build(report, Path.GetExtension(args[3])));
                            return report.Findings.Any(finding => finding.Level == "Review") ? 1 : 0;
                        }
                        var validation = await WorkerWire.Request<WorkerText>("validate", new WorkerRequest(),
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(validation.Body);
                        return validation.ExitCode;
                    case "validate-profile":
                        if (args.Length != 3) break;
                        var profile = await WorkerWire.Request<ProfileReview>("validate-profile", new WorkerRequest {
                            Format = ReviewProfile.ReadFile(args[2]) }, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(Json(profile));
                        return profile.Errors > 0 ? 1 : 0;
                    case "batch":
                        if (args.Length != 2) break;
                        return await Batch(args[1], cancellation);
                    case "diff":
                        if (args.Length < 3 || args.Length > 4 || (args.Length == 4 && args[3] != "--visual")) break;
                        var difference = await WorkerWire.Request<WorkerText>("diff", new WorkerRequest { Visual = args.Length == 4 },
                            ReadBytes(args[1]), ReadBytes(args[2]), cancellation);
                        Console.WriteLine(difference.Body);
                        return difference.ExitCode;
                    case "compare-findings":
                        if (args.Length != 3) break;
                        var delta = await WorkerWire.Request<FindingDelta>("compare-findings", null,
                            ReadBytes(args[2]), ReadBytes(args[1]), cancellation);
                        Console.WriteLine(Json(delta));
                        return delta.Introduced.Any(row => row.Level == "Review") ? 1 : 0;
                    case "privacy":
                    case "diagnose":
                        if (args.Length != 2) break;
                        var checkedDocument = await WorkerWire.Request<WorkerText>(args[0], null, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(checkedDocument.Body);
                        return checkedDocument.ExitCode;
                    case "repair-eof":
                        if (args.Length != 3) break;
                        await SandboxDocument.Repair(args[1], args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", repair = "Restored the terminal EOF marker", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "export":
                        if (args.Length != 3 && (args.Length != 5 || args[3] != "--page")) break;
                        int page = args.Length == 5 ? ReadPage(args[4]) : -1;
                        var export = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await DocumentExport.Save(export, args[2], page, cancellation);
                        Console.WriteLine(Json(new { status = "exported", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "ocr-text":
                        bool writeOcr = args.Length >= 5 && args[args.Length - 2] == "--output";
                        int ocrArgs = args.Length - (writeOcr ? 2 : 0);
                        if (ocrArgs != 3 && (ocrArgs != 8 || args[3] != "--region")) break;
                        string ocrDestination = writeOcr ? args[args.Length - 1] : null;
                        if (writeOcr && !string.Equals(Path.GetExtension(ocrDestination), ".txt", StringComparison.OrdinalIgnoreCase)) break;
                        var ocr = await WorkerWire.Data("ocr-text", new WorkerRequest {
                            Page = ReadPage(args[2]), Region = ocrArgs == 8 ? ReadOcrRegion(args, 4) : null }, ReadBytes(args[1]), cancellation);
                        if (writeOcr) await ExportRecognizedText(ocrDestination, ocr, cancellation);
                        else Console.WriteLine(WorkerWire.Text(ocr));
                        return 0;
                    case "text-areas":
                        if (args.Length != 3) break;
                        int textPage = ReadPage(args[2]);
                        var outlined = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        if (textPage >= outlined.Snapshot.PageCount) throw new InvalidDataException("Choose an existing page.");
                        var frame = await outlined.Display(textPage, 1, 0, cancellation);
                        using (frame.Image) Console.WriteLine(Json(new { page = textPage + 1, areas = frame.TextAreas }));
                        return 0;
                    case "replace-text":
                        if (args.Length != 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var editable = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await editable.Apply(new WorkerEdit { Kind = "replace-text", Page = ReadPage(args[3]),
                            Number = ReadPage(args[4]) + 1, Value = args[5] }, cancellation);
                        await editable.Save(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "replace-ocr-text":
                        if (args.Length != 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var scanned = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        int scanPage = ReadPage(args[3]), lineId = ReadPage(args[4]) + 1;
                        await scanned.RecognizeText(scanPage, cancellation);
                        await scanned.Apply(scanned.ScanReplacement(scanPage, lineId, args[5]), cancellation);
                        await scanned.Save(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "auto-tag-preview":
                        if (args.Length != 2 && (args.Length != 4 || (args[2] != "--review" && args[2] != "--order"))) break;
                        var editedReview = args.Length == 4 ? ReadAutoTagReview(args[3]) : null;
                        var autoTagSource = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        var proposal = await autoTagSource.PreviewAutoTags(cancellation, editedReview);
                        Console.WriteLine(Json(proposal));
                        return proposal.CanApply ? 0 : 1;
                    case "auto-tag":
                        if (args.Length != 4 && (args.Length != 6 || (args[4] != "--review" && args[4] != "--order"))) break;
                        var approvedReview = args.Length == 6 ? ReadAutoTagReview(args[5]) : null;
                        var autoTagInput = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await autoTagInput.SaveAutoTags(args[2], args[3], cancellation, approvedReview);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "make-ocr-copy":
                        if (args.Length != 3 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var imageCopy = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await imageCopy.SaveOcrCopy(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "searchable-ocr":
                        if (args.Length != 3 && ((args.Length != 5 && args.Length != 10) || args[3] != "--page" ||
                            (args.Length == 10 && args[5] != "--region"))) break;
                        int searchablePage = args.Length >= 5 ? ReadPage(args[4]) : -1;
                        var searchableRegion = args.Length == 10 ? ReadOcrRegion(args, 6) : null;
                        var searchableScan = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await searchableScan.SaveSearchableScan(args[2], searchablePage, cancellation, searchableRegion);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "mark":
                        bool note = args.Length == 9 && args[5] == "--note";
                        bool box = args.Length == 10 && args[5] == "--box";
                        if ((!note && !box) || args[3] != "--page" ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var change = new WorkerEdit { Kind = note ? "note" : "box", Page = ReadPage(args[4]),
                            X = ReadPercent(args[6]), Y = ReadPercent(args[7]), Value = note ? args[8] : null,
                            Width = box ? ReadPercent(args[8]) : 0, Height = box ? ReadPercent(args[9]) : 0 };
                        var marked = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await marked.Apply(change, cancellation);
                        await marked.Save(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", page = change.Page + 1, file = Path.GetFileName(args[2]) }));
                        return 0;
                }
                Help();
                return 2;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Cancelled.");
                return 2;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 2;
            }
        }

        private static byte[] ReadBytes(string path) { return ClassicPdf.ReadFile(path); }

        private static AutoTagReviewPlan ReadAutoTagReview(string path)
        {
            const int limit = 256 * 1024;
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var bytes = new BinaryReader(input))
            {
                if (input.Length == 0 || input.Length > limit)
                    throw new InvalidDataException("Choose a nonempty tag review plan of up to 256 KiB.");
                var data = bytes.ReadBytes((int)input.Length);
                int bom = data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf ? 3 : 0;
                var json = new System.Text.UTF8Encoding(false, true).GetString(data, bom, data.Length - bom);
                var root = new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 12 }.DeserializeObject(json) as Dictionary<string, object>;
                object basis, groups;
                object roles;
                if (root == null || !root.TryGetValue("Basis", out basis) || !(basis is string) ||
                    root.Keys.Any(key => key != "Basis" && key != "Groups" && key != "Roles") ||
                    (root.TryGetValue("Groups", out groups) && !(groups is object[])) ||
                    (root.TryGetValue("Roles", out roles) && !(roles is object[])))
                    throw new InvalidDataException("Use a review plan with a Basis string and a Groups or Roles array.");
                return new AutoTagReviewPlan { Basis = (string)basis, Groups = (groups as object[] ?? new object[0]).Select(value =>
                {
                    var group = value as Dictionary<string, object>;
                    object parent, children;
                    if (group == null || group.Count != 2 || !group.TryGetValue("Parent", out parent) || !(parent is int) ||
                        !group.TryGetValue("Children", out children) || !(children is object[]) ||
                        ((object[])children).Any(child => !(child is int)))
                        throw new InvalidDataException("Use integer Parent and Children IDs from the current preview.");
                    return new AutoTagSiblingOrder { Parent = (int)parent, Children = ((object[])children).Cast<int>().ToArray() };
                }).ToArray(), Roles = (roles as object[] ?? new object[0]).Select(value =>
                {
                    var change = value as Dictionary<string, object>;
                    object id, role, scope;
                    if (change == null || change.Keys.Any(key => key != "Id" && key != "Role" && key != "Scope") ||
                        !change.TryGetValue("Id", out id) || !(id is int) || !change.TryGetValue("Role", out role) || !(role is string) ||
                        (change.TryGetValue("Scope", out scope) && scope != null && !(scope is string)))
                        throw new InvalidDataException("Use an integer Id, a Role string and optional Scope string for each role change.");
                    return new AutoTagRoleChange { Id = (int)id, Role = (string)role, Scope = (string)scope };
                }).ToArray() };
            }
        }

        private static async Task SaveStructureEdit(string source, string destination, WorkerEdit edit, CancellationToken cancellation)
        {
            var document = await SandboxDocument.Open(ReadBytes(source), cancellation);
            await document.Apply(edit, cancellation);
            await document.Save(destination, cancellation);
        }

        internal static void SetFormRepairTarget(WorkerEdit edit, string reference, string value)
        {
            var form = ClassicPdf.ParseReferences(reference, 1).Single();
            int mcid;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out mcid))
                throw new InvalidDataException("Enter a nonnegative MCID.");
            edit.TargetNumber = form.Number;
            edit.TargetGeneration = form.Generation;
            edit.Mcid = mcid;
        }

        private static int ReadObjectNumber(string value)
        {
            int number;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1)
                throw new InvalidDataException("Enter a positive PDF object number.");
            return number;
        }

        private static int ReadGeneration(string value)
        {
            int generation;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out generation) || generation > 65535)
                throw new InvalidDataException("Enter an object generation from 0 to 65535.");
            return generation;
        }

        private static int ReadPage(string value)
        {
            int page;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1)
                throw new InvalidDataException("Enter a positive page number.");
            return page - 1;
        }

        private static double ReadPercent(string value)
        {
            double percent;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out percent) || !(percent >= 0 && percent <= 100))
                throw new InvalidDataException("Enter a coordinate or size from 0 to 100 percent.");
            return percent / 100;
        }

        private static TextArea ReadOcrRegion(string[] args, int index)
        {
            var area = new TextArea { X = (float)ReadPercent(args[index]), Y = (float)ReadPercent(args[index + 1]),
                Width = (float)ReadPercent(args[index + 2]), Height = (float)ReadPercent(args[index + 3]) };
            ScannedText.Selection(area);
            return area;
        }

        private static async Task ExportRecognizedText(string destination, byte[] response, CancellationToken cancellation)
        {
            var lines = WorkerWire.Deserialize<TextArea[]>(WorkerWire.Text(response));
            string text = lines.Length == 0 ? "" : string.Join("\n", lines.Select(line => line.Text)) + "\n";
            cancellation.ThrowIfCancellationRequested();
            await VerifiedOutput.Publish(destination, WorkerWire.Bytes(text), verified =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            });
            Console.WriteLine(Json(new { status = "exported", lines = lines.Length, file = Path.GetFileName(destination) }));
        }

        internal static WorkerText Diagnose(byte[] bytes)
        {
            try
            {
                var pdf = new ClassicPdf(bytes);
                int count = 0;
                var objectKinds = new Dictionary<string, int>();
                foreach (var reference in pdf.ObjectReferences())
                {
                    var value = pdf.Resolve(reference);
                    int kindCount;
                    objectKinds.TryGetValue(value.Kind, out kindCount);
                    objectKinds[value.Kind] = kindCount + 1;
                    count++;
                }
                var tags = PdfEdits.Flatten(pdf.Tags).ToArray();
                return new WorkerText { ExitCode = 0, Body = Json(new { status = "parsed", version = pdf.Version, pages = pdf.Pages.Count, objectsResolved = count,
                    revisionsNewestFirst = pdf.RevisionKinds, kinds = objectKinds, tagsResolved = tags.Length,
                    tagsWithPageMcid = tags.Count(tag => tag.Mcid >= 0),
                    scope = "Current xref entries and object syntax; stream payloads and conformance are outside this check" }) };
            }
            catch (InvalidDataException error)
            {
                return new WorkerText { ExitCode = 1, Body = Json(new { status = "review", parser = error.Message, candidateForEofRepair = PdfRepair.HasMissingEof(bytes) }) };
            }
        }

        internal static WorkerText Validation(ClassicPdf document)
        {
            var findings = DocumentAnalysis.Validate(document);
            return new WorkerText
            {
                ExitCode = findings.Any(finding => finding.Level == "Review") ? 1 : 0,
                Body = Json(new { scope = Reports.Scope, findings = findings })
            };
        }

        internal static WorkerText Privacy(ClassicPdf document)
        {
            var sensitive = PrivacyInspection.Scan(document);
            return new WorkerText
            {
                ExitCode = sensitive.Count > 0 ? 1 : 0,
                Body = Json(new { scope = PrivacyInspection.Scope, findings = sensitive })
            };
        }

        internal static object Overview(ClassicPdf pdf)
        {
            var data = new
            {
                version = pdf.Version, pages = pdf.Pages.Count, bytes = pdf.Source.Length,
                sha256 = Fingerprint(pdf.Source), title = DocumentAnalysis.Title(pdf),
                language = DocumentAnalysis.Text(pdf.Catalog.Get("Lang")),
                tagCount = PdfEdits.Flatten(pdf.Tags).Count(), objects = pdf.ObjectReferences().Count()
            };
            return data;
        }

        internal static object Structure(PdfTag tag)
        {
            return new {
                identifier = DocumentAnalysis.ObjectLabel(tag.Reference), type = tag.Dictionary.Get("S").Text, role = tag.Role,
                page = tag.Page >= 0 ? tag.Page + 1 : (int?)null, mcid = tag.Mcid >= 0 ? tag.Mcid : (int?)null,
                alt = DocumentAnalysis.Text(tag.Dictionary.Get("Alt")), actualText = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText")),
                children = tag.Children.Select(Structure).ToArray()
            };
        }

        private static async Task<int> Batch(string directory, CancellationToken cancellation)
        {
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Batch directory does not exist.");
            var files = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .Where(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                .Take(10001).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length > 10000) throw new InvalidDataException("Batch exceeds the 10,000 PDF file budget.");
            if (files.Length == 0) throw new InvalidDataException("Batch directory contains no PDF files.");
            var rows = new List<object>();
            bool warnings = false, errors = false;
            foreach (var path in files)
            {
                cancellation.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                try
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Batch skips reparse points.");
                    var findings = await WorkerWire.Request<BatchSummary>("batch-row", null, ReadBytes(path), null, cancellation);
                    warnings |= findings.Review > 0;
                    rows.Add(new { file = name, review = findings.Review, manual = findings.Manual, rules = findings.Rules });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    errors = true;
                    rows.Add(new { file = name, status = "error", reason = error.Message });
                }
            }
            Console.WriteLine(Json(new { scope = "Top-level PDF files and targeted Pagivault checks", files = rows }));
            return errors ? 2 : warnings ? 1 : 0;
        }

        internal static async Task<WorkerText> Compare(ClassicPdf before, ClassicPdf after, bool visual)
        {
            var structureChanges = new List<object>();
            var original = PdfEdits.Flatten(before.Tags).Select(tag => TagProperties(before, tag)).ToArray();
            var modified = PdfEdits.Flatten(after.Tags).Select(tag => TagProperties(after, tag)).ToArray();
            for (int i = 0; i < Math.Max(original.Length, modified.Length); i++)
            {
                var left = i < original.Length ? original[i] : null;
                var right = i < modified.Length ? modified[i] : null;
                if (Json(left) != Json(right)) structureChanges.Add(new { position = i + 1, before = left, after = right });
            }
            var imageChanges = new List<int>();
            if (visual)
            {
                using (var left = await WindowsRenderer.Open(before.Source))
                using (var right = await WindowsRenderer.Open(after.Source))
                {
                    if (left.PageCount != before.Pages.Count || right.PageCount != after.Pages.Count)
                        throw new InvalidDataException("Renderer and parser disagree on page counts.");
                    for (int page = 0; page < Math.Min(left.PageCount, right.PageCount); page++)
                    {
                        using (var a = await left.Render(page, 1))
                        using (var b = await right.Render(page, 1))
                            if (a.Size != b.Size || !PdfEdits.RasterDigest(a).SequenceEqual(PdfEdits.RasterDigest(b)))
                                imageChanges.Add(page + 1);
                    }
                }
            }
            var oldLanguage = DocumentAnalysis.Text(before.Catalog.Get("Lang"));
            var newLanguage = DocumentAnalysis.Text(after.Catalog.Get("Lang"));
            var oldTitle = DocumentAnalysis.Title(before);
            var newTitle = DocumentAnalysis.Title(after);
            bool changed = before.Pages.Count != after.Pages.Count || oldLanguage != newLanguage || oldTitle != newTitle ||
                structureChanges.Count > 0 || imageChanges.Count > 0;
            return new WorkerText { ExitCode = changed ? 1 : 0, Body = Json(new {
                scope = "Title, language, page count and pre-order tag properties; optional Windows page rasters",
                before = new { pages = before.Pages.Count, title = oldTitle, language = oldLanguage, sha256 = Fingerprint(before.Source) },
                after = new { pages = after.Pages.Count, title = newTitle, language = newLanguage, sha256 = Fingerprint(after.Source) },
                structuralChanges = structureChanges, visualEvaluated = visual, changedPageRasters = imageChanges
            }) };
        }

        internal static string Fingerprint(byte[] source)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "").ToLowerInvariant();
        }

        private static object TagProperties(ClassicPdf pdf, PdfTag tag)
        {
            return new {
                type = tag.Dictionary.Get("S").Text, role = tag.Role, page = tag.Page >= 0 ? tag.Page + 1 : (int?)null, marker = tag.Mcid,
                childCount = tag.Children.Count, alt = DocumentAnalysis.Text(tag.Dictionary.Get("Alt")),
                actualText = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText")),
                headerScope = DocumentAnalysis.HeaderScope(pdf, tag),
                rowSpan = DocumentAnalysis.ReadTableSpan(pdf, tag, "RowSpan"),
                colSpan = DocumentAnalysis.ReadTableSpan(pdf, tag, "ColSpan"),
                headerIdentifiers = DocumentAnalysis.HeaderIdentifiers(pdf, tag)
            };
        }
    }
}
