using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Pagivault.Windows
{
    internal static class Reports
    {
        internal const string Scope = "Targeted structure and metadata checks. Human review and independent validation are required for conformance.";

        internal static void Export(ClassicPdf document, string path)
        {
            Write(path, Build(document, Path.GetExtension(path)));
        }

        internal static void Write(string path, string body)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.WriteLine(body);
        }

        internal static string Build(ClassicPdf document, string extension)
        {
            return Build(new ReportData { Pages = document.Pages.Count, Findings = DocumentAnalysis.Validate(document).ToArray() }, extension);
        }

        internal static string Build(ReportData report, string extension)
        {
            var findings = report.Findings;
            if (findings == null || findings.Length > 30000 || findings.Any(row => row == null))
                throw new InvalidDataException("The isolated worker returned invalid report data.");
            string body;
            switch (extension.ToLowerInvariant())
            {
                case ".json": body = Cli.Json(new { scope = Scope, pages = report.Pages, findings = findings }); break;
                case ".md":
                    body = "# Pagivault accessibility inspection\r\n\r\n" + Scope + "\r\n\r\n" +
                    string.Join("\r\n\r\n", findings.Select(row => "## " + Markdown(row.Rule + " · " + row.Level) + "\r\n\r\n" +
                            Markdown(row.Evidence) + "\r\n\r\n" + Markdown(row.Reference) +
                            (row.Object == null ? "" : "\r\n\r\n" + Markdown(row.Object + (row.Page.HasValue ? " · Page " + row.Page : "")))));
                    break;
                case ".html":
                    body = "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Pagivault accessibility inspection</title></head>" +
                        "<body><main><h1>Pagivault accessibility inspection</h1><p>" + WebUtility.HtmlEncode(Scope) + "</p>" +
                        string.Join("", findings.Select(row => "<section><h2>" + WebUtility.HtmlEncode(row.Rule + " · " + row.Level) +
                            "</h2><p>" + WebUtility.HtmlEncode(row.Evidence) + "</p><p>" + WebUtility.HtmlEncode(row.Reference) + "</p>" +
                            (row.Object == null ? "" : "<p>" + WebUtility.HtmlEncode(row.Object + (row.Page.HasValue ? " · Page " + row.Page : "")) + "</p>") +
                            "</section>")) + "</main></body></html>";
                    break;
                default: throw new InvalidDataException("Choose .json, .md or .html for the report.");
            }
            return body;
        }

        private static string Markdown(string text)
        {
            var escaped = new StringBuilder();
            foreach (char ch in text ?? "")
            {
                if (ch < 32 || (ch == '-' && escaped.Length == 0) || "\\`*_{}[]()#+.!<>&|~".IndexOf(ch) >= 0)
                    escaped.Append("&#").Append((int)ch).Append(';');
                else escaped.Append(ch);
            }
            return escaped.ToString();
        }
    }
}
