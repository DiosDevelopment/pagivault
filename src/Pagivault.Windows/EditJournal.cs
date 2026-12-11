using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal sealed class EditJournal
    {
        private readonly ClassicPdf source;
        private readonly List<Action<PdfEdits>> history = new List<Action<PdfEdits>>();
        private int position;
        private PdfEdits edits;

        internal ClassicPdf Preview { get; private set; }
        internal int Count { get { return position; } }
        internal bool CanRedo { get { return position < history.Count; } }

        internal EditJournal(ClassicPdf source)
        {
            this.source = source;
            Preview = source;
            edits = new PdfEdits(source);
        }

        internal void Apply(Action<PdfEdits> command)
        {
            if (position >= 250) throw new InvalidDataException("Save the active edits before exceeding the editing history budget.");
            Replay(history.Take(position).Concat(new[] { command }));
            if (CanRedo) history.RemoveRange(position, history.Count - position);
            history.Add(command);
            position++;
        }

        internal void Undo()
        {
            if (position > 0)
            {
                Replay(history.Take(position - 1));
                position--;
            }
        }

        internal void Redo()
        {
            if (CanRedo)
            {
                Replay(history.Take(position + 1));
                position++;
            }
        }

        private void Replay(IEnumerable<Action<PdfEdits>> commands)
        {
            var candidate = new PdfEdits(source);
            foreach (var command in commands) command(candidate);
            var preview = candidate.Preview();
            edits = candidate;
            Preview = preview;
        }

        internal PdfTag SourceTag(PdfTag selected)
        {
            return PdfEdits.Flatten(source.Tags).Single(tag => ClassicPdf.Same(tag.Reference, selected.Reference));
        }

        internal Task Save(string path, WindowsRenderer renderer) { return edits.Save(path, renderer); }
    }
}
