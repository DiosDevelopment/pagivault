"""Exercise the desktop worker, selection and edit controls in a Tk session."""

import argparse
import ctypes
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from time import monotonic, sleep
import tkinter as tk
from unittest.mock import patch

from PIL import ImageGrab

from pagivault.app import Workbench
from tests.fixtures import tagged


def wait(root, condition, status):
    deadline = monotonic() + 15
    while monotonic() < deadline:
        root.update()
        if condition():
            return
        sleep(0.02)
    raise RuntimeError(f"Desktop smoke timed out. Status was {status.get()!r}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--screenshot", type=Path)
    args = parser.parse_args()
    with TemporaryDirectory() as temp:
        path = tagged(Path(temp) / "tagged-example.pdf")
        root = tk.Tk()
        app = Workbench(root)
        app.open(path)
        wait(root, lambda: app.path == path, app.status)
        app.tree.selection_set("8:0")
        wait(root, lambda: app.selection == (8, 0), app.status)
        assert "Approximate object bounds" in app.properties.get("1.0", "end")
        app.show_overview()
        wait(root, lambda: app.selection is None, app.status)
        x, y = app.origin
        app.canvas.event_generate("<Button-1>", x=x + 95, y=y + 130)
        wait(root, lambda: app.selection == (8, 0), app.status)
        app.set_zoom(1.5)
        wait(root, lambda: app.zoom == 1.5, app.status)
        app.rotate()
        wait(root, lambda: app.rotation == 90, app.status)
        app.rotate()
        wait(root, lambda: app.rotation == 180, app.status)
        app.rotate()
        wait(root, lambda: app.rotation == 270, app.status)
        app.rotate()
        wait(root, lambda: app.rotation == 0, app.status)
        app.inspect_selection()
        wait(root, lambda: app.status.get() == "Inspecting 8 0 r", app.status)
        assert "/Diagram" in app.objects.get("1.0", "end")
        app.begin_edit()
        wait(root, lambda: app.editing, app.status)
        app.change("edit_text", app.selection, "/Alt", "Solid teal rectangle")
        wait(root, lambda: app.pending == 1, app.status)
        app.change("move", app.selection, 1)
        wait(root, lambda: app.pending == 2, app.status)
        assert app.tree.get_children("7:0") == ("9:0", "8:0")
        app.change("undo")
        wait(root, lambda: app.pending == 1, app.status)
        assert app.tree.get_children("7:0") == ("8:0", "9:0")
        destination = Path(temp) / "saved.pdf"
        with patch("pagivault.app.filedialog.asksaveasfilename", return_value=str(destination)):
            app.save_pdf()
        wait(root, lambda: app.status.get() == "Saved saved.pdf and verified all 1 page(s).", app.status)
        assert destination.is_file()
        if args.screenshot:
            if sys.platform != "win32":
                raise RuntimeError("Window-only screenshots in this smoke test require Windows.")
            root.update()
            get_ancestor = ctypes.windll.user32.GetAncestor
            get_ancestor.argtypes = (ctypes.c_void_p, ctypes.c_uint)
            get_ancestor.restype = ctypes.c_void_p
            window = get_ancestor(root.winfo_id(), 2)
            if not window:
                raise RuntimeError("The Pagivault window handle is unavailable.")
            shot = ImageGrab.grab(window=window)
            if min(shot.size) < 500 or shot.convert("RGB").getextrema() == ((0, 0),) * 3:
                raise RuntimeError("Windows did not provide the Pagivault window image.")
            args.screenshot.parent.mkdir(parents=True, exist_ok=True)
            shot.save(args.screenshot)
        app.change("undo")
        wait(root, lambda: app.pending == 0, app.status)
        app.close()
        root.mainloop()
        print("Desktop smoke passed: open, bidirectional selection, zoom, rotation, object details, edit, undo and Save As.")


if __name__ == "__main__":
    main()
