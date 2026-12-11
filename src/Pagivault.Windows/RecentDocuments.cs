using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed class RecentDocuments
    {
        private readonly string path;
        private readonly List<string> files;
        internal bool Enabled { get; private set; }
        internal IList<string> Paths { get { return files.AsReadOnly(); } }

        internal RecentDocuments(string directory)
        {
            path = Path.Combine(directory, "recent-documents.txt");
            files = new List<string>();
            Enabled = File.Exists(path);
            if (!Enabled) return;
            try
            {
                if (new FileInfo(path).Length <= 65536)
                    files.AddRange(File.ReadLines(path, Encoding.UTF8).Where(Path.IsPathRooted).Distinct(StringComparer.OrdinalIgnoreCase).Take(10));
            }
            catch (IOException) { Enabled = false; }
            catch (UnauthorizedAccessException) { Enabled = false; }
        }

        internal void SetEnabled(bool enabled)
        {
            if (enabled == Enabled) return;
            if (enabled)
            {
                Write(new string[0]);
                Enabled = true;
            }
            else
            {
                File.Delete(path);
                files.Clear();
                Enabled = false;
            }
        }

        internal void Record(string file)
        {
            if (!Enabled) return;
            var paths = new[] { file }.Concat(files).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
            Write(paths);
            files.Clear();
            files.AddRange(paths);
        }

        internal void Clear()
        {
            if (Enabled) Write(new string[0]);
            files.Clear();
        }

        private void Write(string[] paths)
        {
            var directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, ".pagivault-recent-" + Guid.NewGuid().ToString("N"));
            bool created = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                        foreach (var item in paths) writer.WriteLine(item);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                created = false;
            }
            finally { if (created) File.Delete(temporary); }
        }
    }
}
