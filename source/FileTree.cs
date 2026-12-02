using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PortableGitHub
{
    internal sealed class FileTree : TreeView
    {
        private bool updating;
        private readonly List<TreeNode> leaves = new List<TreeNode>();
        public event EventHandler CheckedFilesChanged;

        public FileTree()
        {
            Dock = DockStyle.Fill;
            CheckBoxes = true;
            HideSelection = false;
            ShowNodeToolTips = true;
            // File and folder labels retain text status when colors are unavailable.
            BeforeCheck += delegate(object sender, TreeViewCancelEventArgs args)
            {
                var file = args.Node.Tag as FileEntry;
                if (file != null && file.Change == LocalChange.Removed) args.Cancel = true;
            };
            AfterCheck += delegate(object sender, TreeViewEventArgs args)
            {
                if (updating) return;
                UpdateChecks(() => SetSubtree(args.Node, args.Node.Checked));
            };
        }

        public List<FileEntry> SelectedFiles()
        {
            return leaves.Where(node => node.Checked).Select(node => (FileEntry)node.Tag).ToList();
        }

        public void Fill(IEnumerable<FileEntry> files, bool onlyChanged, HashSet<string> previouslyChecked)
        {
            var collapsed = new HashSet<string>(StringComparer.Ordinal);
            bool first = Nodes.Count == 0;
            foreach (TreeNode node in Folders(Nodes))
                if (!node.IsExpanded) collapsed.Add(node.Name);
            var folders = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
            UpdateChecks(() =>
            {
                Nodes.Clear();
                leaves.Clear();
                foreach (FileEntry file in files)
                {
                    string[] parts = file.Path.Split('/');
                    if (onlyChanged && file.Change == LocalChange.Unchanged) continue;
                    TreeNodeCollection children = Nodes;
                    string prefix = "";
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        prefix = LocalFiles.Join(prefix, parts[i]);
                        TreeNode folder;
                        if (!folders.TryGetValue(prefix, out folder))
                        {
                            folder = new TreeNode(parts[i]) { Name = prefix, ToolTipText = prefix };
                            children.Add(folder);
                            folders.Add(prefix, folder);
                        }
                        children = folder.Nodes;
                    }
                    var node = new TreeNode(parts[parts.Length - 1] + Suffix(file.Change))
                    {
                        Tag = file, ForeColor = ColorFor(file.Change),
                        ToolTipText = file.Path + "  •  " + file.Size.ToString("N0") + " B",
                        Checked = file.Change != LocalChange.Removed && previouslyChecked.Contains(file.Path)
                    };
                    children.Add(node);
                    leaves.Add(node);
                }
                foreach (var folder in folders.OrderBy(pair => pair.Value.Level))
                {
                    if (onlyChanged || (!collapsed.Contains(folder.Key) && (!first || folder.Value.Level == 0)))
                        folder.Value.Expand();
                }
            });
        }

        public void Mark(bool value, bool changesOnly)
        {
            UpdateChecks(() =>
            {
                foreach (TreeNode node in leaves)
                {
                    var file = (FileEntry)node.Tag;
                    if (file.Change == LocalChange.Removed) continue;
                    node.Checked = value && (!changesOnly || file.Change == LocalChange.Added || file.Change == LocalChange.Modified);
                }
            });
        }

        private void UpdateChecks(Action action)
        {
            updating = true;
            BeginUpdate();
            try
            {
                action();
                var unselectable = new HashSet<TreeNode>();
                foreach (TreeNode node in Folders(Nodes).Reverse())
                {
                    var active = node.Nodes.Cast<TreeNode>()
                        .Where(child => child.Tag == null ? !unselectable.Contains(child) :
                            ((FileEntry)child.Tag).Change != LocalChange.Removed).ToList();
                    if (active.Count == 0) unselectable.Add(node);
                    node.Checked = active.Count != 0 && active.All(child => child.Checked);
                }
            }
            finally { EndUpdate(); updating = false; }
            if (CheckedFilesChanged != null) CheckedFilesChanged(this, EventArgs.Empty);
        }

        private static IEnumerable<TreeNode> Folders(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.Tag != null) continue;
                yield return node;
                foreach (TreeNode child in Folders(node.Nodes)) yield return child;
            }
        }

        private static void SetSubtree(TreeNode node, bool value)
        {
            if (node.Tag != null && ((FileEntry)node.Tag).Change == LocalChange.Removed) return;
            node.Checked = value;
            foreach (TreeNode child in node.Nodes) SetSubtree(child, value);
        }

        private static string Suffix(LocalChange state)
        {
            switch (state)
            {
                case LocalChange.Added: return "  [新增]";
                case LocalChange.Modified: return "  [修改]";
                case LocalChange.Removed: return "  [删除]";
                case LocalChange.Unreadable: return "  [未能比较]";
                case LocalChange.NoBaseline: return "  [未记录]";
                default: return "  [未变]";
            }
        }

        private static Color ColorFor(LocalChange state)
        {
            switch (state)
            {
                case LocalChange.Added: return Color.DarkGreen;
                case LocalChange.Modified: return Color.DarkBlue;
                case LocalChange.Removed: return Color.DimGray;
                case LocalChange.Unreadable: return Color.DarkRed;
                default: return Color.Empty;
            }
        }
    }
}
