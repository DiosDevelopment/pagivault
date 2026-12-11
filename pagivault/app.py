"""Tk desktop workbench with a single serialized document worker."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from threading import Event
import tkinter as tk
from tkinter import filedialog, messagebox, simpledialog, ttk

import pikepdf
from PIL import ImageTk

from .document import Document
from .structure import label, ref


class Workbench:
    def __init__(self, root):
        self.root = root
        self.worker = ThreadPoolExecutor(max_workers=1, thread_name_prefix="PDF")
        self.cancel = Event()
        self.document = None  # Worker-owned handle.
        self.busy = self.closing = self.editing = False
        self.path = None
        self.tags = {}
        self.selection = None
        self.page = self.rotation = 0
        self.zoom = 1.0
        self.frame = self.photo = None
        self.pending = self.undone = 0
        self.dark = True
        self.status = tk.StringVar(value="Open a PDF to inspect its pages and structure.")
        self.page_text = tk.StringVar()
        self.position = tk.StringVar()
        self.object_query = tk.StringVar(value="trailer")
        root.title("Pagivault")
        root.geometry("1260x780")
        root.minsize(900, 560)
        root.protocol("WM_DELETE_WINDOW", self.close)
        self.style = ttk.Style(root)
        self.style.theme_use("clam")
        self.build()
        self.theme()

    def build(self):
        top = ttk.Frame(self.root, padding=(12, 8))
        top.pack(fill="x")
        ttk.Label(top, text="Pagivault", style="Brand.TLabel").pack(side="left", padx=(0, 18))
        self.button(top, "Open PDF", self.pick, side="left")
        self.begin_button = self.button(top, "Edit in memory", self.begin_edit, side="left")
        self.save_button = self.button(top, "Save PDF as", self.save_pdf, side="left")
        self.report_button = self.button(top, "Export report", self.save_report, side="left")
        self.button(top, "Theme", self.toggle_theme, side="right")
        self.root.bind("<Control-o>", lambda _event: self.pick())
        self.root.bind("<Control-Shift-S>", lambda _event: self.save_pdf())
        self.root.bind("<Control-z>", lambda _event: self.change("undo"))
        self.root.bind("<Control-y>", lambda _event: self.change("redo"))
        self.root.bind("<Escape>", lambda _event: self.cancel.set())

        panes = ttk.Panedwindow(self.root, orient="horizontal")
        panes.pack(fill="both", expand=True, padx=10, pady=(0, 6))
        left = ttk.Frame(panes, padding=6, width=235)
        middle = ttk.Frame(panes, padding=4, width=620)
        right = ttk.Frame(panes, padding=6, width=370)
        panes.add(left, weight=1)
        panes.add(middle, weight=4)
        panes.add(right, weight=2)

        heading = ttk.Frame(left)
        heading.pack(fill="x", pady=(0, 6))
        ttk.Label(heading, text="Logical structure", style="Section.TLabel").pack(side="left")
        self.button(heading, "Overview", self.show_overview, side="right")
        self.tree = ttk.Treeview(left, show="tree", selectmode="browse")
        tree_scroll = ttk.Scrollbar(left, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=tree_scroll.set)
        tree_scroll.pack(side="right", fill="y")
        self.tree.pack(fill="both", expand=True)
        self.tree.bind("<<TreeviewSelect>>", self.select_tag)

        nav = ttk.Frame(middle, padding=(0, 0, 0, 6))
        nav.pack(fill="x")
        self.button(nav, "Previous", lambda: self.navigate(self.page - 1), side="left")
        page_entry = ttk.Entry(nav, textvariable=self.page_text, width=5)
        page_entry.pack(side="left", padx=4)
        page_entry.bind("<Return>", self.go_to_page)
        self.button(nav, "Next", lambda: self.navigate(self.page + 1), side="left")
        ttk.Label(nav, textvariable=self.position).pack(side="left", padx=6)
        view = ttk.Frame(middle, padding=(0, 0, 0, 6))
        view.pack(fill="x")
        self.button(view, "Zoom −", lambda: self.set_zoom(self.zoom / 1.25), side="left")
        self.button(view, "Zoom +", lambda: self.set_zoom(self.zoom * 1.25), side="left")
        self.button(view, "Fit page", self.fit_page, side="left")
        self.button(view, "Fit width", self.fit_width, side="left")
        self.button(view, "Rotate", self.rotate, side="left")
        viewport = ttk.Frame(middle)
        viewport.pack(fill="both", expand=True)
        viewport.columnconfigure(0, weight=1)
        viewport.rowconfigure(0, weight=1)
        self.canvas = tk.Canvas(viewport, highlightthickness=1, takefocus=True)
        vs = ttk.Scrollbar(viewport, orient="vertical", command=self.canvas.yview)
        hs = ttk.Scrollbar(viewport, orient="horizontal", command=self.canvas.xview)
        self.canvas.configure(xscrollcommand=hs.set, yscrollcommand=vs.set)
        self.canvas.grid(row=0, column=0, sticky="nsew")
        vs.grid(row=0, column=1, sticky="ns")
        hs.grid(row=1, column=0, sticky="ew")
        self.canvas.bind("<Configure>", lambda _event: self.paint())
        self.canvas.bind("<MouseWheel>", lambda event: self.canvas.yview_scroll(-int(event.delta / 120), "units"))
        self.canvas.bind("<Up>", lambda _event: self.canvas.yview_scroll(-1, "units"))
        self.canvas.bind("<Down>", lambda _event: self.canvas.yview_scroll(1, "units"))
        self.canvas.bind("<Button-1>", self.select_content)

        book = ttk.Notebook(right)
        book.pack(fill="both", expand=True)
        properties, objects, findings, edits = [ttk.Frame(book, padding=6) for _ in range(4)]
        for panel, name in zip((properties, objects, findings, edits), ("Properties", "Objects", "Findings", "Edits")):
            book.add(panel, text=name)
        self.properties = self.text_panel(properties)
        row = ttk.Frame(objects)
        row.pack(fill="x")
        query = ttk.Entry(row, textvariable=self.object_query)
        query.pack(side="left", fill="x", expand=True)
        query.bind("<Return>", lambda _event: self.inspect_object())
        self.button(row, "Inspect", self.inspect_object, side="left")
        shortcuts = ttk.Frame(objects)
        shortcuts.pack(fill="x", pady=5)
        self.button(shortcuts, "Trailer", lambda: self.inspect_object("trailer"), side="left")
        self.button(shortcuts, "Catalog", lambda: self.inspect_object("catalog"), side="left")
        self.button(shortcuts, "Selected tag", self.inspect_selection, side="left")
        ttk.Label(objects, text="Enter an object ID such as 8 0 R.").pack(anchor="w", pady=(0, 4))
        self.references = ttk.Combobox(objects, state="readonly")
        self.references.pack(fill="x", pady=(0, 5))
        self.references.bind("<<ComboboxSelected>>", lambda _event: self.inspect_object(self.references.get()))
        self.objects = self.text_panel(objects, fixed=True)
        self.finding_choice = ttk.Combobox(findings, state="readonly")
        self.finding_choice.pack(fill="x", pady=(0, 5))
        self.finding_choice.bind("<<ComboboxSelected>>", self.jump_to_finding)
        self.findings = self.text_panel(findings)
        commands = ttk.Frame(edits)
        commands.pack(fill="x")
        self.edit_controls = [
            self.button(commands, "Language", self.edit_language, side="left"),
            self.button(commands, "Figure /Alt", self.edit_alt, side="left"),
        ]
        order = ttk.Frame(edits)
        order.pack(fill="x", pady=5)
        self.edit_controls.extend((
            self.button(order, "Move up", lambda: self.change("move", self.selection, -1), side="left"),
            self.button(order, "Move down", lambda: self.change("move", self.selection, 1), side="left"),
            self.button(order, "Undo", lambda: self.change("undo"), side="left"),
            self.button(order, "Redo", lambda: self.change("redo"), side="left"),
        ))
        self.edits = self.text_panel(edits)
        ttk.Label(self.root, textvariable=self.status, padding=(12, 5)).pack(fill="x")
        self.update_edits()

    @staticmethod
    def button(parent, name, command, **position):
        button = ttk.Button(parent, text=name, command=command, width=0)
        button.pack(padx=(0, 4), **position)
        return button

    def text_panel(self, parent, fixed=False):
        box = tk.Text(parent, width=32, wrap="word", relief="flat", padx=8, pady=8,
                      font="TkFixedFont" if fixed else "TkDefaultFont", state="disabled")
        scroll = ttk.Scrollbar(parent, orient="vertical", command=box.yview)
        box.configure(yscrollcommand=scroll.set)
        scroll.pack(side="right", fill="y")
        box.pack(fill="both", expand=True)
        return box

    @staticmethod
    def put(box, value):
        box.configure(state="normal")
        box.delete("1.0", "end")
        box.insert("1.0", value)
        box.configure(state="disabled")

    def toggle_theme(self):
        self.dark = not self.dark
        self.theme()

    def theme(self):
        background, surface, border, foreground, accent, canvas = (
            ("#0e131b", "#1b2533", "#303e50", "#e8edf5", "#4bc8c5", "#111925") if self.dark
            else ("#edf1f5", "#ffffff", "#a4b0bd", "#192635", "#006c6a", "#dce4ed")
        )
        self.accent = accent
        self.root.configure(background=background)
        self.style.configure(".", background=background, foreground=foreground, bordercolor=border,
                             fieldbackground=surface, arrowcolor=foreground, selectbackground=accent,
                             selectforeground=background, focuscolor=accent)
        self.style.configure("Brand.TLabel", font=("TkDefaultFont", 16, "bold"), foreground=accent)
        self.style.configure("Section.TLabel", font=("TkDefaultFont", 10, "bold"))
        self.style.configure("TButton", padding=(8, 4), background=surface, lightcolor=border, darkcolor=border)
        self.style.map("TButton", background=[("active", border)], foreground=[("disabled", "#81909e")])
        for scrollbar in ("Vertical.TScrollbar", "Horizontal.TScrollbar"):
            self.style.configure(scrollbar, troughcolor=background, background=surface,
                                 bordercolor=border, lightcolor=border, darkcolor=surface)
        self.style.configure("Treeview", background=surface, rowheight=25)
        self.style.map("Treeview", background=[("selected", accent)], foreground=[("selected", background)])
        self.style.map("TNotebook.Tab", foreground=[("selected", accent)], background=[("selected", surface)])
        self.canvas.configure(background=canvas, highlightbackground=border, highlightcolor=accent)
        for widget in (self.properties, self.objects, self.findings, self.edits):
            widget.configure(background=surface, foreground=foreground, selectbackground=accent,
                             selectforeground=background)
        self.paint()

    def submit(self, status, action, done, failed=None):
        if self.busy or self.closing:
            return
        self.busy = True
        self.cancel.clear()
        self.status.set(status)
        future = self.worker.submit(action)

        def poll():
            if self.closing:
                return
            if not future.done():
                self.root.after(25, poll)
                return
            self.busy = False
            try:
                result = future.result()
            except Exception as error:
                if failed and failed(error):
                    return
                self.status.set(str(error))
                messagebox.showerror("Pagivault", str(error), parent=self.root)
            else:
                done(result)

        self.root.after(25, poll)

    def pick(self):
        if self.busy:
            return
        if self.pending and not messagebox.askyesno("Open PDF", "Close this editing session and open another PDF?", parent=self.root):
            return
        path = filedialog.askopenfilename(parent=self.root, filetypes=[("PDF documents", "*.pdf"), ("All files", "*.*")])
        if path:
            self.open(Path(path))

    def open(self, path, password=""):
        def read():
            opened = Document(path, password)
            try:
                frame = opened.renderer.render(0)
                overview = opened.overview(0)
                checks = opened.checks()
            except BaseException:
                opened.close()
                raise
            if self.document:
                self.document.close()
            self.document = opened
            return frame, overview, opened.structure.tags, checks, ref(opened.pdf.Root)

        def ready(result):
            self.frame, self.overview, tags, self.checks, self.catalog = result
            self.path, self.selection, self.editing = path, None, False
            self.page = self.rotation = self.pending = self.undone = 0
            self.zoom = 1
            self.root.title(f"{path.name} — Pagivault")
            self.rebuild_tree(tags)
            self.update_document()
            self.update_edits()
            self.put(self.objects, "Choose Trailer, Catalog, or an object ID.")
            self.references.configure(values=())
            self.references.set("")
            self.status.set(f"Opened {path.name} for inspection.")

        def password_required(error):
            if isinstance(error, (pikepdf.PasswordError, PermissionError)):
                entered = simpledialog.askstring("Encrypted PDF", "Enter the PDF owner password.", show="•", parent=self.root)
                if entered is not None:
                    self.open(path, entered)
                else:
                    self.status.set("Encrypted PDF open cancelled.")
                return True
            return False

        self.submit("Opening PDF and rendering page 1…", read, ready, password_required)

    @staticmethod
    def tag_id(identifier):
        return f"{identifier[0]}:{identifier[1]}"

    def rebuild_tree(self, tags):
        self.tags = tags
        self.tree.delete(*self.tree.get_children())
        for tag in tags.values():
            iid = self.tag_id(tag.identifier)
            parent = self.tag_id(tag.parent)
            if not self.tree.exists(parent):
                parent = ""
            role = f" → {tag.role}" if tag.type != tag.role else ""
            self.tree.insert(parent, "end", iid=iid, text=f"{tag.type}{role}   {label(tag.identifier)}", open=True)
        if self.selection in tags:
            self.tree.selection_set(self.tag_id(self.selection))

    def select_tag(self, _event):
        selected = self.tree.selection()
        if not selected:
            return
        identifier = tuple(int(piece) for piece in selected[0].split(":"))
        if identifier == self.selection:
            return
        if self.busy:
            if self.selection:
                self.tree.selection_set(self.tag_id(self.selection))
            return
        self.selection = identifier
        tag = self.tags[self.selection]
        if tag.page is not None and tag.page != self.page:
            self.navigate(tag.page)
        else:
            self.update_document()

    def show_overview(self):
        if not self.busy and self.frame:
            self.selection = None
            self.tree.selection_remove(*self.tree.selection())
            self.update_document()

    def jump_to_finding(self, _event):
        index = self.finding_choice.current()
        if self.busy or index < 0:
            return
        check = self.checks[index]
        if check.object_id in self.tags:
            iid = self.tag_id(check.object_id)
            self.tree.selection_set(iid)
            self.tree.see(iid)
        else:
            self.show_overview()
            self.finding_choice.current(index)

    def select_content(self, event):
        if self.busy or self.frame is None:
            return
        self.canvas.focus_set()
        x = self.canvas.canvasx(event.x) - self.origin[0]
        y = self.canvas.canvasy(event.y) - self.origin[1]
        hits = {mcid for mcid, bounds in self.frame.regions.items()
                if any(left <= x <= right and top <= y <= bottom for left, top, right, bottom in bounds)}
        tags = [tag for tag in self.tags.values() if tag.page == self.page and hits.intersection(tag.mcids)]
        if len(tags) == 1:
            iid = self.tag_id(tags[0].identifier)
            self.tree.selection_set(iid)
            self.tree.see(iid)
        elif len(tags) > 1:
            self.status.set("Overlapping matches: " + ", ".join(label(tag.identifier) for tag in tags))

    def go_to_page(self, _event):
        try:
            self.navigate(int(self.page_text.get()) - 1)
        except ValueError:
            self.status.set("Enter a page number.")

    def set_zoom(self, zoom):
        self.navigate(self.page, zoom=max(0.05, min(zoom, 8.0)))

    def fit_page(self):
        if self.frame:
            width, height = self.frame.image.size
            self.set_zoom(self.zoom * min(max(1, self.canvas.winfo_width() - 32) / width,
                                          max(1, self.canvas.winfo_height() - 32) / height))

    def fit_width(self):
        if self.frame:
            self.set_zoom(self.zoom * max(1, self.canvas.winfo_width() - 32) / self.frame.image.width)

    def rotate(self):
        self.navigate(self.page, rotation=(self.rotation + 90) % 360)

    def navigate(self, page, *, zoom=None, rotation=None):
        if not self.path or self.busy:
            return
        if not 0 <= page < self.overview["Pages"]:
            self.status.set(f"Choose a page from 1 to {self.overview['Pages']}.")
            return
        zoom = self.zoom if zoom is None else zoom
        rotation = self.rotation if rotation is None else rotation

        def render():
            return self.document.renderer.render(page, zoom, rotation), self.document.overview(page)

        def displayed(result):
            if self.cancel.is_set():
                self.status.set("Page render discarded.")
                return
            self.page, self.zoom, self.rotation = page, zoom, rotation
            self.frame, self.overview = result
            self.canvas.xview_moveto(0)
            self.canvas.yview_moveto(0)
            self.update_document()
            self.status.set(f"{self.path.name}   •   Page {page + 1}")

        self.submit(f"Rendering page {page + 1}…", render, displayed)

    def paint(self):
        self.canvas.delete("all")
        if self.frame is None:
            self.canvas.create_text(self.canvas.winfo_width() // 2, self.canvas.winfo_height() // 2,
                                    text="Open a PDF to view its pages", fill=self.accent)
            return
        width, height = self.frame.image.size
        x = max(16, (self.canvas.winfo_width() - width) // 2)
        y = max(16, (self.canvas.winfo_height() - height) // 2)
        self.origin = x, y
        self.canvas.configure(scrollregion=(0, 0, x + width + 16, y + height + 16))
        self.canvas.create_image(x, y, anchor="nw", image=self.photo)
        tag = self.tags.get(self.selection)
        if tag and tag.page == self.page:
            for mcid in tag.mcids:
                for left, top, right, bottom in self.frame.regions.get(mcid, ()):
                    bounds = (x + left, y + top, x + right, y + bottom)
                    self.canvas.create_rectangle(*bounds, outline="#08272c", width=5)
                    self.canvas.create_rectangle(*bounds, outline="#54f0e5", width=2)

    def update_document(self):
        self.photo = ImageTk.PhotoImage(self.frame.image)
        self.page_text.set(str(self.page + 1))
        self.position.set(f"/ {self.overview['Pages']}   ·   {self.zoom:.0%}")
        tag = self.tags.get(self.selection)
        values = self.overview.copy()
        if tag:
            values = {
                "Structure type": tag.type, "Mapped role": tag.role, "Object": label(tag.identifier),
                "Parent": label(tag.parent), "Page": tag.page + 1 if tag.page is not None else "Unknown",
                "MCIDs": ", ".join(map(str, tag.mcids)) or "None resolved", "Alt": tag.alt or "Absent or empty",
                "ActualText": tag.actual_text or "Absent or empty", "Language": tag.language or "Absent",
                "Overlay": ("Approximate object bounds" if tag.page == self.page and any(
                    mcid in self.frame.regions for mcid in tag.mcids) else "No mapped bounds on the displayed page"),
                **{f"Mapping detail {index}": issue for index, issue in enumerate(tag.unsupported, 1)},
            }
        self.put(self.properties, "\n\n".join(f"{key}\n{value}" for key, value in values.items()))
        checks = sorted(self.checks, key=lambda check: check.object_id != self.selection)
        self.finding_choice.configure(values=[
            f"{c.rule} · {c.status}" + (f" · {label(c.object_id)}" if c.object_id else "")
            for c in self.checks
        ])
        self.finding_choice.set("Navigate to a finding")
        self.put(self.findings, "Local inspection checks\n\n" + "\n\n".join(
            f"{c.rule} · {c.status}" + (f" · Page {c.page}" if c.page else "")
            + f"\n{c.evidence}\n{c.guidance}\n{c.reference}\n{c.limitation}" for c in checks))
        self.paint()

    def inspect_selection(self):
        if self.selection:
            self.inspect_object(label(self.selection))

    def inspect_object(self, query=None):
        if self.busy or not self.path:
            return
        query = query or self.object_query.get()
        query = query.strip().lower()
        if query in ("catalog", "trailer"):
            identifier = self.catalog if query == "catalog" else "trailer"
        else:
            try:
                pieces = query.removesuffix("r").split()
                identifier = (int(pieces[0]), int(pieces[1]) if len(pieces) == 2 else 0)
                if not 1 <= len(pieces) <= 2 or min(identifier) < 0:
                    raise ValueError
            except (ValueError, IndexError):
                self.status.set("Enter an object number and optional generation.")
                return

        def ready(result):
            body, links = result
            self.object_query.set(query)
            self.put(self.objects, body)
            self.references.configure(values=[label(link) for link in links])
            self.references.set("Follow an indirect reference" if links else "No indirect references")
            self.status.set(f"Inspecting {query}")

        self.submit("Resolving PDF object…", lambda: self.document.object_details(identifier), ready)

    def begin_edit(self):
        if not self.path or self.busy or self.editing:
            return

        def ready(_result):
            self.editing = True
            self.status.set("Editing session started. Save PDF as writes a separate, verified PDF.")
            self.update_edits()

        self.submit("Checking editing eligibility…", lambda: self.document.require_editable(), ready)

    def edit_language(self):
        if self.editing and not self.busy:
            value = simpledialog.askstring("Document language", "Catalog /Lang (for example en-US)", parent=self.root)
            if value is not None:
                self.change("edit_text", self.catalog, "/Lang", value)

    def edit_alt(self):
        tag = self.tags.get(self.selection)
        if self.editing and not self.busy and tag and tag.role == "/Figure":
            value = simpledialog.askstring("Figure description", "Alternate description",
                                           initialvalue=tag.alt or "", parent=self.root)
            if value is not None:
                self.change("edit_text", tag.identifier, "/Alt", value)

    def change(self, operation, *arguments):
        if not self.editing or self.busy:
            return

        def apply():
            document = self.document
            getattr(document, operation)(*arguments)
            return (document.structure.tags, document.checks(), document.overview(self.page),
                    list(document.history), len(document.future))

        def ready(result):
            tags, self.checks, self.overview, history, self.undone = result
            self.pending = len(history)
            self.rebuild_tree(tags)
            self.update_document()
            self.update_edits(history)
            self.status.set(f"{self.pending} operation(s) applied to the editing session.")

        self.submit("Updating structure…", apply, ready)

    def update_edits(self, history=()):
        self.begin_button.configure(state="normal" if self.path and not self.editing else "disabled")
        self.save_button.configure(state="normal" if self.pending else "disabled")
        self.report_button.configure(state="normal" if self.path else "disabled")
        for button in self.edit_controls:
            button.configure(state="normal" if self.editing else "disabled")
        summary = "\n\n".join(f"{item.description}\n{item.timestamp}\nBefore: {item.before!r}\nAfter: {item.after!r}"
                              for item in history)
        self.put(self.edits, summary or ("No operations applied." if self.editing else "Use Edit in memory to begin."))

    def save_report(self):
        if not self.path or self.busy:
            return
        path = filedialog.asksaveasfilename(parent=self.root, defaultextension=".json",
                                            filetypes=[("JSON report", "*.json"), ("HTML report", "*.html"),
                                                       ("Markdown report", "*.md")])
        if path:
            self.submit("Writing validation report…", lambda: self.document.export_report(path),
                        lambda _result: self.status.set(f"Report written to {Path(path).name}."))

    def save_pdf(self):
        if not self.pending or self.busy:
            return
        path = filedialog.asksaveasfilename(parent=self.root, initialfile=f"{self.path.stem}-edited.pdf",
                                            defaultextension=".pdf", filetypes=[("PDF document", "*.pdf")])
        if path:
            self.submit("Exporting and comparing page renders. Esc cancels between pages.",
                        lambda: self.document.export_pdf(path, cancelled=self.cancel.is_set),
                        lambda count: self.status.set(f"Saved {Path(path).name} and verified all {count} page(s)."))

    def close(self):
        if self.closing:
            return
        if self.pending and not messagebox.askyesno("Close Pagivault", "Close the current in-memory editing session?", parent=self.root):
            return
        self.closing = True
        self.cancel.set()
        self.status.set("Closing PDF session…")

        def cleanup():
            if self.document:
                self.document.close()

        future = self.worker.submit(cleanup)

        def finish():
            if not future.done():
                self.root.after(25, finish)
                return
            self.worker.shutdown()
            self.root.destroy()

        self.root.after(25, finish)


def main():
    parser = argparse.ArgumentParser(description="Pagivault PDF inspection workbench")
    parser.add_argument("pdf", nargs="?", type=Path)
    arguments = parser.parse_args()
    root = tk.Tk()
    workbench = Workbench(root)
    if arguments.pdf:
        root.after_idle(lambda: workbench.open(arguments.pdf))
    root.mainloop()
