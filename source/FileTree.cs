using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
            BorderStyle = BorderStyle.None;
            ShowLines = false;
            FullRowSelect = true;
            if (!SystemInformation.HighContrast) DrawMode = TreeViewDrawMode.OwnerDrawText;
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
                        Tag = file,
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

        protected override void OnDrawNode(DrawTreeNodeEventArgs args)
        {
            base.OnDrawNode(args);
            if (DrawMode == TreeViewDrawMode.Normal || args.Node == null || args.Bounds.Height == 0)
            {
                args.DrawDefault = true;
                return;
            }
            var file = args.Node.Tag as FileEntry;
            Graphics graphics = args.Graphics;
            bool selected = (args.State & TreeNodeStates.Selected) != 0;
            int left = Math.Max(0, args.Bounds.Left);
            int right = ClientSize.Width;
            if (right <= left) { args.DrawDefault = true; return; }
            int y = args.Bounds.Top;
            Color row = selected ? Color.FromArgb(237, 229, 250) :
                args.Node.Checked ? Color.FromArgb(249, 245, 255) : BackColor;
            using (var brush = new SolidBrush(row))
                graphics.FillRectangle(brush, left, y, right - left, args.Bounds.Height);
            using (var line = new Pen(Color.FromArgb(239, 235, 245)))
                graphics.DrawLine(line, left, args.Bounds.Bottom - 1, right, args.Bounds.Bottom - 1);
            int glyphY = y + (args.Bounds.Height - 16) / 2;
            DrawGlyph(graphics, new Point(left + 4, glyphY), file == null);
            string title = file == null ? args.Node.Text : file.Path.Substring(file.Path.LastIndexOf('/') + 1);
            int textEnd = right - 10;
            if (file != null && !selected && right - left > 162)
                textEnd = DrawStatus(graphics, args.Bounds, right, file.Change) - 9;
            if (file != null && (selected || right - left <= 162)) title = args.Node.Text;
            var label = new Rectangle(left + 27, y, Math.Max(1, textEnd - left - 27), args.Bounds.Height);
            var color = file != null && file.Change == LocalChange.Removed ? Color.FromArgb(113, 102, 125) : ForeColor;
            TextRenderer.DrawText(graphics, title, Font, label, color, TextFormatFlags.NoPrefix |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            if (selected && Focused)
                ControlPaint.DrawFocusRectangle(graphics, new Rectangle(left + 1, y + 2, right - left - 3, args.Bounds.Height - 4));
        }

        private static int DrawStatus(Graphics graphics, Rectangle row, int right, LocalChange state)
        {
            Color fill = Color.FromArgb(244, 241, 247);
            Color ink = Color.FromArgb(97, 87, 110);
            switch (state)
            {
                case LocalChange.Added: fill = Color.FromArgb(229, 246, 236); ink = Color.FromArgb(27, 102, 67); break;
                case LocalChange.Modified: fill = Color.FromArgb(237, 227, 252); ink = Color.FromArgb(86, 46, 143); break;
                case LocalChange.Removed:
                case LocalChange.Unreadable: fill = Color.FromArgb(252, 236, 233); ink = Color.FromArgb(151, 56, 54); break;
            }
            var pill = new Rectangle(right - 79, row.Top + (row.Height - 22) / 2, 68, 22);
            DesktopDrawing.Surface(graphics, pill, 8, fill, Color.Empty);
            TextRenderer.DrawText(graphics, Suffix(state).Trim().Trim('[', ']'), SystemFonts.MessageBoxFont,
                pill, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            return pill.Left;
        }

        private static void DrawGlyph(Graphics graphics, Point origin, bool folder)
        {
            SmoothingMode mode = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int x = origin.X, y = origin.Y;
            using (var pen = new Pen(folder ? Color.FromArgb(112, 67, 176) : Color.FromArgb(117, 105, 134), 1.35F))
            {
                Point[] path = folder ? new[] { new Point(x + 1, y + 13), new Point(x + 1, y + 4), new Point(x + 6, y + 4),
                    new Point(x + 8, y + 6), new Point(x + 16, y + 6), new Point(x + 16, y + 13) } :
                    new[] { new Point(x + 3, y + 14), new Point(x + 3, y + 2), new Point(x + 10, y + 2),
                    new Point(x + 14, y + 6), new Point(x + 14, y + 14) };
                graphics.DrawPolygon(pen, path);
                if (!folder) graphics.DrawLines(pen, new[] { new Point(x + 10, y + 2), new Point(x + 10, y + 6), new Point(x + 14, y + 6) });
            }
            graphics.SmoothingMode = mode;
        }
    }
}
