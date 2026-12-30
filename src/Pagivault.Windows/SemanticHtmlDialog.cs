using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

namespace Pagivault.Windows
{
    internal sealed class SemanticHtmlDialog : Form
    {
        private static readonly HashSet<string> Elements = new HashSet<string>(StringComparer.Ordinal) {
            "html", "head", "title", "body", "main", "aside", "section", "div",
            "h1", "h2", "h3", "h4", "h5", "h6", "p", "figure", "figcaption", "ol", "ul", "li",
            "table", "caption", "thead", "tbody", "tfoot", "tr", "th", "td"
        };

        private readonly TaskCompletionSource<bool> renderReady = new TaskCompletionSource<bool>();
        internal Task<bool> RenderReady { get { return renderReady.Task; } }

        internal SemanticHtmlDialog(string markup, bool dark, Func<Task> export)
        {
            string safeMarkup = Prepare(markup, dark);
            Text = "Semantic HTML preview";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(880, 650);
            MinimumSize = new Size(545, 365);
            ShowInTaskbar = false;

            var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = "Semantic HTML views" };
            var rendered = new TabPage("Rendered");
            var source = new TabPage("HTML source");
            source.Controls.Add(new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                WordWrap = false, ScrollBars = ScrollBars.Both, Text = markup,
                AccessibleName = "Exact HTML export source" });
            tabs.TabPages.Add(rendered);
            tabs.TabPages.Add(source);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(8, 6, 8, 0) };
            var save = new Button { Text = "&Export HTML…", AutoSize = true };
            var close = new Button { Text = "&Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            var status = new Label { AutoSize = true, Margin = new Padding(12, 6, 0, 0), Text = "Loading HTML…" };
            actions.Controls.AddRange(new Control[] { save, close, status });
            Controls.Add(tabs);
            Controls.Add(actions);
            CancelButton = close;
            save.Click += async delegate
            {
                save.Enabled = false;
                try { await export(); }
                finally { if (!IsDisposed) save.Enabled = true; }
            };
            Shown += delegate
            {
                try
                {
                    var browser = new WebBrowser { Dock = DockStyle.Fill, AllowNavigation = false,
                        AllowWebBrowserDrop = false, IsWebBrowserContextMenuEnabled = false,
                        WebBrowserShortcutsEnabled = false, AccessibleName = "Rendered semantic HTML" };
                    browser.Navigating += (sender, args) => args.Cancel = !string.Equals(args.Url.AbsoluteUri, "about:blank", StringComparison.Ordinal);
                    browser.NewWindow += (sender, args) => args.Cancel = true;
                    browser.DocumentCompleted += delegate
                    {
                        if (browser.Document == null || browser.Document.Body == null ||
                            browser.Document.GetElementById("pagivault-semantic-content") == null) return;
                        status.Text = "Preview of the current draft.";
                        renderReady.TrySetResult(true);
                    };
                    rendered.Controls.Add(browser);
                    browser.DocumentText = safeMarkup;
                }
                catch (Exception)
                {
                    tabs.SelectedTab = source;
                    status.Text = "Windows HTML display unavailable. Showing source.";
                    renderReady.TrySetResult(false);
                }
            };
            FormClosed += delegate { renderReady.TrySetResult(false); };
        }

        internal static string Prepare(string markup, bool dark)
        {
            if (string.IsNullOrEmpty(markup) || markup.Length > SemanticPreview.Limit ||
                !markup.StartsWith(SemanticPreview.Doctype, StringComparison.Ordinal))
                throw new InvalidDataException("The worker returned an invalid semantic HTML document.");
            const string head = "<head>";
            string metadata = head + SemanticPreview.Metadata;
            int at = markup.IndexOf(metadata, StringComparison.Ordinal);
            if (at < 0) throw new InvalidDataException("Semantic HTML metadata is missing.");

            // Validate the complete document. Remove only the exact, trusted HTML5 doctype and metadata
            // before checking the strictly nested elements and attributes with the XML reader.
            string xml = markup.Remove(at + head.Length, SemanticPreview.Metadata.Length).Substring(SemanticPreview.Doctype.Length);
            using (var input = new StringReader(xml))
            using (var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = SemanticPreview.Limit }))
            {
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        string element = reader.Name;
                        if (!Elements.Contains(element) || reader.NamespaceURI.Length != 0 || reader.Depth > 128)
                            throw new InvalidDataException("Semantic HTML contains an unsupported element.");
                        while (reader.MoveToNextAttribute())
                            if (reader.NamespaceURI.Length != 0 || !AllowedAttribute(element, reader.Name, reader.Value))
                                throw new InvalidDataException("Semantic HTML contains an unsupported attribute.");
                        reader.MoveToElement();
                    }
                    else if (reader.NodeType != XmlNodeType.EndElement && reader.NodeType != XmlNodeType.Text &&
                        reader.NodeType != XmlNodeType.Whitespace && reader.NodeType != XmlNodeType.SignificantWhitespace)
                        throw new InvalidDataException("Semantic HTML contains unsupported markup.");
                }
            }

            string css = SystemInformation.HighContrast ? "" : "<style>body{font:16px 'Segoe UI',sans-serif;line-height:1.6;margin:26px;" +
                (dark ? "background:#111821;color:#ecf3fa;" : "background:#f8fafc;color:#192535;") +
                "}main,aside,figure,section{display:block}table{border-collapse:collapse}th,td{border:1px solid #607487;padding:5px 10px}" +
                "caption,figcaption{font-weight:600}aside{border-top:1px solid #607487;margin-top:24px;padding-top:10px}</style>";
            return markup.Remove(at + head.Length, SemanticPreview.Metadata.Length).Insert(at + head.Length,
                "<meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\">" +
                SemanticPreview.Metadata.Replace("base-uri", "style-src 'unsafe-inline'; base-uri") + css)
                .Replace("<main>", "<main id=\"pagivault-semantic-content\">");
        }

        private static bool AllowedAttribute(string element, string name, string value)
        {
            if (element == "html" && name == "lang" || element == "aside" && name == "aria-label") return true;
            if (element == "ol" && name == "type") return value == "1" || value == "I" || value == "i" || value == "A" || value == "a";
            if (element == "div" && name == "role") return value == "list" || value == "listitem";
            if (element != "th" && element != "td") return false;
            if (name == "id" || name == "headers") return true;
            if (name == "scope") return value == "row" || value == "col";
            int count;
            return (name == "rowspan" || name == "colspan") &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) && count > 1;
        }
    }
}
