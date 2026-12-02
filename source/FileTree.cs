using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace PortableGitHub
{
    internal sealed class FileTree : TreeView
    {
        private bool updating;
        private const int PageSize = 120;
        private readonly HashSet<string> expanded = new HashSet<string>(StringComparer.Ordinal);
        private readonly ImageList icons;
        private FileTreeModel model;
        private bool onlyChanged;
        private int restoreBudget;

        private sealed class PageMarker
        {
            public TreeFolder Folder;
            public int FolderIndex, FileIndex;
        }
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
            icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(19, 17) };
            icons.Images.Add("blank", new Bitmap(19, 17, PixelFormat.Format32bppArgb));
            icons.Images.Add("folder", CreateGlyph(true));
            icons.Images.Add("file", CreateGlyph(false));
            ImageList = icons;
            if (!SystemInformation.HighContrast) DrawMode = TreeViewDrawMode.OwnerDrawText;

            BeforeCheck += delegate(object sender, TreeViewCancelEventArgs args)
            {
                if (updating) return;
                var file = args.Node.Tag as TreeFile;
                var folder = args.Node.Tag as TreeFolder;
                if ((file == null && folder == null) ||
                    (file != null && file.Entry.Change == LocalChange.Removed) ||
                    (folder != null && CountSelectable(folder) == 0)) args.Cancel = true;
            };
            AfterCheck += delegate(object sender, TreeViewEventArgs args)
            {
                if (updating || model == null) return;
                var file = args.Node.Tag as TreeFile;
                var folder = args.Node.Tag as TreeFolder;
                if (file != null)
                {
                    model.Select(file, args.Node.Checked);
                    UpdateChecks(() => RefreshParents(args.Node.Parent));
                }
                else if (folder != null)
                {
                    model.SelectFolder(folder, args.Node.Checked, onlyChanged);
                    UpdateChecks(() =>
                    {
                        RefreshRows(args.Node.Nodes);
                        RefreshParents(args.Node);
                    });
                }
            };
            BeforeExpand += delegate(object sender, TreeViewCancelEventArgs args)
            {
                var folder = args.Node.Tag as TreeFolder;
                if (folder == null) return;
                if (args.Node.Nodes.Count == 1 && args.Node.Nodes[0].Tag == null)
                {
                    args.Node.Nodes.Clear();
                    AddRows(args.Node.Nodes, new PageMarker { Folder = folder });
                }
                expanded.Add(folder.Path);
            };
            AfterCollapse += delegate(object sender, TreeViewEventArgs args)
            {
                var folder = args.Node.Tag as TreeFolder;
                if (folder != null) expanded.Remove(folder.Path);
            };
            NodeMouseClick += delegate(object sender, TreeNodeMouseClickEventArgs args)
            {
                if (args.Button == MouseButtons.Left) LoadMore(args.Node);
            };
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && LoadMore(SelectedNode))
            {
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ImageList = null;
                icons.Dispose();
            }
            base.Dispose(disposing);
        }

        public int SelectionCount { get { return model == null ? 0 : model.Selected.Count; } }

        public List<FileEntry> SelectedFiles()
        {
            return model == null ? new List<FileEntry>() :
                model.Selected.Select(file => file.Entry).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public void Fill(FileTreeModel files, bool changesOnly)
        {
            model = files;
            onlyChanged = changesOnly;
            if (onlyChanged)
                foreach (TreeFile file in model.Selected.Where(item => item.Entry.Change == LocalChange.Unchanged).ToArray())
                    model.Select(file, false);
            UpdateChecks(() =>
            {
                Nodes.Clear();
                restoreBudget = 12;
                AddRows(Nodes, new PageMarker { Folder = files.Root });
                restoreBudget = 0;
            });
        }

        private int CountSelectable(TreeFolder folder)
        {
            return onlyChanged ? folder.ChangedSelectable : folder.Selectable;
        }

        private void AddRows(TreeNodeCollection nodes, PageMarker cursor)
        {
            TreeFolder folder = cursor.Folder;
            int count = 0;
            while (cursor.FolderIndex < folder.Folders.Count)
            {
                TreeFolder child = folder.Folders[cursor.FolderIndex];
                if (onlyChanged && child.Changed == 0) { cursor.FolderIndex++; continue; }
                if (count == PageSize) break;
                cursor.FolderIndex++;
                var node = new TreeNode(child.Name) { Tag = child, ToolTipText = child.Path,
                    Checked = CountSelectable(child) > 0 && child.Checked == CountSelectable(child),
                    ImageKey = "folder", SelectedImageKey = "folder" };
                node.Nodes.Add(new TreeNode());
                nodes.Add(node);
                if (restoreBudget > 0 && expanded.Contains(child.Path))
                {
                    restoreBudget--;
                    node.Expand();
                }
                count++;
            }
            if (cursor.FolderIndex == folder.Folders.Count)
                while (cursor.FileIndex < folder.Files.Count)
                {
                    TreeFile file = folder.Files[cursor.FileIndex];
                    FileEntry entry = file.Entry;
                    if (onlyChanged && entry.Change == LocalChange.Unchanged) { cursor.FileIndex++; continue; }
                    if (count == PageSize) break;
                    cursor.FileIndex++;
                    int slash = entry.Path.LastIndexOf('/');
                    nodes.Add(new TreeNode(entry.Path.Substring(slash + 1) + Suffix(entry.Change))
                    {
                        Tag = file, ToolTipText = entry.Path + "  •  " + entry.Size.ToString("N0") + " B",
                        Checked = model.Selected.Contains(file), ImageKey = "file", SelectedImageKey = "file"
                    });
                    count++;
                }
            if (cursor.FolderIndex < folder.Folders.Count || cursor.FileIndex < folder.Files.Count)
                nodes.Add(new TreeNode("显示更多…") { Tag = cursor, ImageKey = "blank", SelectedImageKey = "blank" });
        }

        private bool LoadMore(TreeNode node)
        {
            var marker = node == null ? null : node.Tag as PageMarker;
            if (marker == null) return false;
            var siblings = node.Parent == null ? Nodes : node.Parent.Nodes;
            int first = node.Index;
            UpdateChecks(() =>
            {
                node.Remove();
                AddRows(siblings, marker);
                if (first < siblings.Count)
                {
                    SelectedNode = siblings[first];
                    SelectedNode.EnsureVisible();
                }
            });
            return true;
        }

        public void Mark(bool value, bool changesOnly)
        {
            if (model == null) return;
            UpdateChecks(() =>
            {
                if (changesOnly)
                {
                    foreach (TreeFile file in model.Selected.ToArray()) model.Select(file, false);
                    SelectChanges(model.Root);
                }
                else model.SelectFolder(model.Root, value, onlyChanged);
                RefreshRows(Nodes);
            });
        }

        private void SelectChanges(TreeFolder folder)
        {
            if (folder.ChangedSelectable == 0) return;
            foreach (TreeFile file in folder.Files)
                if (file.Entry.Change == LocalChange.Added || file.Entry.Change == LocalChange.Modified)
                    model.Select(file, true);
            foreach (TreeFolder child in folder.Folders) SelectChanges(child);
        }

        private void UpdateChecks(Action action)
        {
            updating = true;
            BeginUpdate();
            try { action(); }
            finally { EndUpdate(); updating = false; }
            if (CheckedFilesChanged != null) CheckedFilesChanged(this, EventArgs.Empty);
        }

        private void RefreshRows(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                RefreshCheck(node);
                RefreshRows(node.Nodes);
            }
        }

        private void RefreshParents(TreeNode node)
        {
            for (var current = node; current != null; current = current.Parent) RefreshCheck(current);
        }

        private void RefreshCheck(TreeNode node)
        {
            var file = node.Tag as TreeFile;
            if (file != null) node.Checked = model.Selected.Contains(file);
            var folder = node.Tag as TreeFolder;
            if (folder != null) node.Checked = CountSelectable(folder) > 0 && folder.Checked == CountSelectable(folder);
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
            var leaf = args.Node.Tag as TreeFile;
            var file = leaf == null ? null : leaf.Entry;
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
            string title = file == null ? args.Node.Text : file.Path.Substring(file.Path.LastIndexOf('/') + 1);
            int textEnd = right - 10;
            if (file != null && !selected && right - left > 162)
                textEnd = DrawStatus(graphics, args.Bounds, right, file.Change) - 9;
            if (file != null && (selected || right - left <= 162)) title = args.Node.Text;
            var label = new Rectangle(left + 4, y, Math.Max(1, textEnd - left - 4), args.Bounds.Height);
            var color = file != null && file.Change == LocalChange.Removed ? Color.FromArgb(113, 102, 125) : ForeColor;
            if (args.Node.Tag is PageMarker) color = Color.FromArgb(86, 46, 143);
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

        private static Bitmap CreateGlyph(bool folder)
        {
            var glyph = new Bitmap(19, 17, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(glyph))
                DrawGlyph(graphics, new Point(1, 0), folder);
            return glyph;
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
