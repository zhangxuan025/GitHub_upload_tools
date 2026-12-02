using System;
using System.Collections.Generic;
using System.Threading;

namespace PortableGitHub
{
    internal sealed class TreeFile
    {
        public FileEntry Entry;
        public TreeFolder Parent;
    }

    internal sealed class TreeFolder
    {
        public string Path;
        public string Name;
        public TreeFolder Parent;
        public readonly List<TreeFolder> Folders = new List<TreeFolder>();
        public readonly List<TreeFile> Files = new List<TreeFile>();
        public int Selectable, Changed, ChangedSelectable, Checked;
    }

    internal sealed class FileTreeModel
    {
        public readonly TreeFolder Root = new TreeFolder { Path = "", Name = "" };
        internal readonly HashSet<TreeFile> Selected = new HashSet<TreeFile>();

        public static FileTreeModel Build(IEnumerable<FileEntry> files, HashSet<string> prior, CancellationToken cancellation)
        {
            var model = new FileTreeModel();
            var folders = new Dictionary<string, TreeFolder>(StringComparer.Ordinal) { { "", model.Root } };
            foreach (FileEntry file in files)
            {
                cancellation.ThrowIfCancellationRequested();
                int slash = file.Path.LastIndexOf('/');
                TreeFolder parent = Folder(slash < 0 ? "" : file.Path.Substring(0, slash), folders);
                var leaf = new TreeFile { Entry = file, Parent = parent };
                parent.Files.Add(leaf);
                bool changed = file.Change != LocalChange.Unchanged;
                bool canSelect = file.Change != LocalChange.Removed;
                for (var current = parent; current != null; current = current.Parent)
                {
                    if (canSelect) current.Selectable++;
                    if (changed) current.Changed++;
                    if (changed && canSelect) current.ChangedSelectable++;
                }
                if (canSelect && prior.Contains(file.Path)) model.Select(leaf, true);
            }
            foreach (TreeFolder folder in folders.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                folder.Folders.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
                folder.Files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Entry.Path, b.Entry.Path));
            }
            return model;
        }

        private static TreeFolder Folder(string path, Dictionary<string, TreeFolder> folders)
        {
            TreeFolder existing;
            if (folders.TryGetValue(path, out existing)) return existing;
            int slash = path.LastIndexOf('/');
            TreeFolder parent = Folder(slash < 0 ? "" : path.Substring(0, slash), folders);
            var created = new TreeFolder { Path = path, Name = path.Substring(slash + 1), Parent = parent };
            parent.Folders.Add(created);
            folders.Add(path, created);
            return created;
        }

        public void Select(TreeFile file, bool value)
        {
            if (file.Entry.Change == LocalChange.Removed ||
                !(value ? Selected.Add(file) : Selected.Remove(file))) return;
            for (var parent = file.Parent; parent != null; parent = parent.Parent)
                parent.Checked += value ? 1 : -1;
        }

        public void SelectFolder(TreeFolder folder, bool value, bool changesOnly)
        {
            if (changesOnly && folder.Changed == 0) return;
            foreach (TreeFile file in folder.Files)
                if (!changesOnly || file.Entry.Change != LocalChange.Unchanged) Select(file, value);
            foreach (TreeFolder child in folder.Folders) SelectFolder(child, value, changesOnly);
        }
    }
}
