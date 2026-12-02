using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PortableGitHub
{
    internal sealed partial class MainWindow
    {
        private static readonly Color Canvas = Color.FromArgb(245, 243, 249);
        private static readonly Color Surface = Color.White;
        private static readonly Color Muted = Color.FromArgb(97, 89, 111);
        private static readonly Color Border = Color.FromArgb(181, 170, 199);
        private static readonly Color Divider = Color.FromArgb(226, 220, 233);
        private static readonly Color Tint = Color.FromArgb(246, 243, 250);
        private static readonly Color AccentHover = Color.FromArgb(81, 39, 165);
        private static readonly Color AccentSoft = Color.FromArgb(236, 226, 255);
        private static readonly Color ErrorInk = Color.FromArgb(153, 27, 27);
        private static readonly Color NavHover = Color.FromArgb(58, 46, 75);
        private static readonly Color NavActive = Color.FromArgb(238, 229, 252);
        private static readonly Color NavText = Color.FromArgb(223, 215, 234);
        private const int SettingsPageIndex = 4;

        private readonly Panel deck = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        private readonly List<Control> pages = new List<Control>();
        private readonly List<Button> navigation = new List<Button>();
        private readonly Label pageTitle = new Label { AutoSize = true, Margin = Padding.Empty };
        private readonly Label selectedFilesLabel = new Label { AutoSize = true };
        private readonly Label settingsFeedback = Line("仓库设置按工作目录分别保存。", Muted);
        private Label directoryLabel;
        private readonly Label targetLabel = new Label { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true };
        private readonly TextBox historyNote = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Tint, Height = 110, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "所选提交的完整说明" };
        private readonly ProgressBar progress = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 35,
            Width = 96, Height = 6, Visible = false };
        private Button cancelScan;
        private int currentPage = -1;
        private bool logOpen;

        private void BuildWorkspace(Button createButton)
        {
            SuspendLayout();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var menu = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Ink, Margin = Padding.Empty,
                Padding = new Padding(26, 12, 24, 0), WrapContents = false };
            var glyph = new Panel { Width = 34, Height = 34, Margin = new Padding(0, 4, 10, 0) };
            glyph.Paint += DrawBrand;
            menu.Controls.Add(glyph);
            menu.Controls.Add(new Label { Text = "GitHub 上传助手", Font = new Font(Font.FontFamily, 14F, FontStyle.Bold),
                ForeColor = Surface, AutoSize = true, Margin = new Padding(0, 8, 29, 0) });
            AddNav(menu, "上传文件", 0);
            AddNav(menu, "拉取文件", 1);
            AddNav(menu, "仓库对比", 2);
            AddNav(menu, "历史与回退", 3);
            AddNav(menu, "仓库与令牌", SettingsPageIndex);
            layout.Controls.Add(menu, 0, 0);

            var workspace = Stack(4);
            workspace.Margin = Padding.Empty;
            workspace.Padding = new Padding(26, 22, 26, 14);
            workspace.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            workspace.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.Controls.Add(workspace, 0, 1);

            var header = Stack(2);
            header.ColumnCount = 2;
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 342));
            header.Margin = new Padding(0, 0, 0, 19);
            pageTitle.Font = new Font(Font.FontFamily, 24F, FontStyle.Bold);
            header.Controls.Add(pageTitle, 0, 0);
            directoryLabel = Line("工作目录  " + root, Muted);
            directoryLabel.AccessibleDescription = root;
            header.Controls.Add(directoryLabel, 0, 1);
            targetLabel.Height = 28;
            targetLabel.ForeColor = AccentHover;
            targetLabel.TextAlign = ContentAlignment.MiddleRight;
            targetLabel.Margin = new Padding(0, 9, 0, 0);
            header.Controls.Add(targetLabel, 1, 0);
            header.SetColumnSpan(directoryLabel, 2);
            workspace.Controls.Add(header, 0, 0);
            workspace.Controls.Add(deck, 0, 1);

            var footer = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, Dock = DockStyle.Fill,
                AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status.Margin = new Padding(0, 10, 10, 4);
            status.AccessibleName = "操作状态";
            progress.Anchor = AnchorStyles.Left;
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(progress, 1, 0);
            var logButton = Button("展开操作记录", false);
            logButton.Margin = new Padding(0);
            logButton.Click += delegate
            {
                logOpen = !logOpen;
                workspace.RowStyles[3].Height = logOpen ? 90 : 0;
                log.Visible = logOpen;
                logButton.Text = logOpen ? "收起操作记录" : "展开操作记录";
            };
            cancelScan = Button("取消操作", () =>
            {
                if (scanCancellation == null) return;
                userCancelled = true;
                cancelScan.Enabled = false;
                status.Text = "正在取消…";
                scanCancellation.Cancel();
            });
            cancelScan.Visible = false;
            footer.Controls.Add(cancelScan, 2, 0);
            footer.Controls.Add(logButton, 3, 0);
            workspace.Controls.Add(footer, 0, 2);
            log.Margin = new Padding(0, 7, 0, 0);
            log.BorderStyle = BorderStyle.FixedSingle;
            log.BackColor = Surface;
            log.AccessibleName = "操作记录";
            log.Visible = false;
            workspace.Controls.Add(log, 0, 3);

            BuildTabs();
            AddPage(UploadPage());
            AddPage(PullPage());
            AddPage(ComparisonPage());
            AddPage(HistoryPage());
            AddPage(SettingsPage(createButton));
            owner.TextChanged += delegate { RepositoryEdited(); };
            repo.TextChanged += delegate { RepositoryEdited(); };
            branch.TextChanged += delegate { RepositoryEdited(); };
            UpdateTargetLabel();
            Controls.Add(layout);
            ShowPage(0);
            ResumeLayout();
        }

        private static void DrawBrand(object sender, PaintEventArgs e)
        {
            DesktopDrawing.Surface(e.Graphics, new Rectangle(0, 0, 33, 33), 10, Accent, Color.Empty);
            using (var pen = new Pen(Color.White, 1.65F))
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.DrawLine(pen, 11, 13, 11, 22);
                e.Graphics.DrawBezier(pen, 12, 19, 19, 19, 22, 17, 22, 13);
                e.Graphics.DrawEllipse(pen, 8.7F, 8, 4.6F, 4.6F);
                e.Graphics.DrawEllipse(pen, 8.7F, 22, 4.6F, 4.6F);
                e.Graphics.DrawEllipse(pen, 19.7F, 8, 4.6F, 4.6F);
            }
        }

        private void AddNav(FlowLayoutPanel menu, string title, int index)
        {
            var item = (WorkspaceButton)Button(title, false);
            item.Margin = new Padding(0, 0, 7, 0);
            item.MinimumSize = new Size(0, 40);
            item.ForeColor = NavText;
            item.FocusColor = AccentSoft;
            item.FlatAppearance.MouseOverBackColor = NavHover;
            item.FlatAppearance.MouseDownBackColor = NavHover;
            item.Click += delegate { ShowPage(index); };
            menu.Controls.Add(item);
            navigation.Add(item);
        }

        private void AddPage(Control page)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            deck.Controls.Add(page);
            pages.Add(page);
        }

        private void ShowPage(int index)
        {
            if (index == currentPage) return;
            if (currentPage == SettingsPageIndex)
            {
                token.UseSystemPasswordChar = true;
                reveal.Text = "显示";
                TryLocalAction(SaveContext, "无法保存目录设置");
            }
            currentPage = index;
            for (int i = 0; i < pages.Count; i++)
            {
                bool active = i == index;
                pages[i].Visible = active;
                Button item = navigation[i];
                item.BackColor = active ? NavActive : Ink;
                item.ForeColor = active ? Ink : NavText;
                item.FlatAppearance.BorderColor = item.BackColor;
                item.FlatAppearance.MouseOverBackColor = active ? NavActive : NavHover;
                item.FlatAppearance.MouseDownBackColor = item.FlatAppearance.MouseOverBackColor;
                item.AccessibleDescription = active ? "当前页面" : "";
            }
            pageTitle.Text = navigation[index].Text;
        }

        private void UpdateTargetLabel()
        {
            targetLabel.Text = owner.Text.Trim().Length == 0 || repo.Text.Trim().Length == 0
                ? "尚未配置仓库  ·  在「仓库与令牌」中设置"
                : owner.Text.Trim() + "/" + repo.Text.Trim() + "   ·   " +
                    (branch.Text.Trim().Length == 0 ? "默认分支" : branch.Text.Trim());
        }

        private void RepositoryEdited()
        {
            UpdateTargetLabel();
            ClearComparison();
            settingsFeedback.ForeColor = Muted;
            settingsFeedback.Text = "保存后，此目录会记住仓库和分支。";
        }

        private Control UploadPage()
        {
            localTree.AccessibleName = "本地文件树";
            localTree.ItemHeight = 34;
            localTree.ForeColor = Ink;
            comparison.ForeColor = Muted;
            comparison.Margin = new Padding(0, 6, 0, 6);
            selectedFilesLabel.ForeColor = Muted;
            selectedFilesLabel.Margin = new Padding(0, 2, 0, 9);
            Action countFiles = () => selectedFilesLabel.Text = "已勾选 " + localTree.SelectionCount + " 个文件";
            localTree.CheckedFilesChanged += delegate { countFiles(); };
            countFiles();
            var list = ListCard("本地文件", localTree,
                Row(Operation("扫描本地", Scan), Operation("完整校验", VerifyFiles), Button("勾选变更", () => localTree.Mark(true, true)),
                    Button("全选", () => localTree.Mark(true, false)), Button("清空", () => localTree.Mark(false, false))),
                Row(recurse, hidden, onlyChanged), comparison);
            var options = SettingsCard("提交到 GitHub",
                Field("提交说明", commitMessage), Field("仓库内的目标子目录（选填）", uploadPrefix),
                Row(newBranch), Row(onlyNew), selectedFilesLabel,
                FullButton(Operation("上传所选文件", Upload, true)),
                Line("上传前检查令牌与本机数据", Muted));
            var baselineButton = Operation("记录当前状态", RecordBaseline);
            baselineButton.Margin = new Padding(0, 16, 0, 0);
            Append(options, FullButton(baselineButton));
            return Columns(list, options);
        }

        private Control PullPage()
        {
            remoteList.AccessibleName = "远程文件列表";
            ResizeColumns(remoteList, 0, 105);
            return Columns(ListCard("远程文件", remoteList, Row(Operation("读取远程文件", LoadRemote),
                    Button("全选", () => Mark(remoteList, true)), Button("清空", () => Mark(remoteList, false)))),
                SettingsCard("拉取设置", Field("本地目标子目录（选填）", pullPrefix), Row(overwrite),
                    FullButton(Operation("拉取所选文件", Pull, true))));
        }

        private Control HistoryPage()
        {
            historyList.AccessibleName = "提交历史";
            ResizeColumns(historyList, 2, 84, 140);
            return Columns(ListCard("提交历史", historyList, Row(Operation("读取提交", LoadHistory))),
                SettingsCard("提交详情", Field("所选提交的说明", historyNote), Field("回退说明（选填）", revertMessage),
                    FullButton(Operation("预览并回退", Revert, true))));
        }

        private Control SettingsPage(Button createButton)
        {
            var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
            var workspace = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            workspace.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var creationDescription = Field("新仓库简介（选填）", description);
            var creationAction = FullButton(createButton);
            Action showCreation = () =>
            {
                publicRepo.Visible = create.Checked;
                creationDescription.Visible = create.Checked;
                creationAction.Visible = create.Checked;
            };
            var repositoryCard = SettingsCard("仓库",
                Field("GitHub 用户名 / 所有者", owner), Field("仓库名（必填）", repo),
                Field("分支（留空用默认分支）", branch),
                FullButton(Operation("保存仓库设置", SaveRepository, true)), settingsFeedback, Row(create, publicRepo),
                creationDescription, creationAction);
            create.CheckedChanged += delegate { showCreation(); };
            showCreation();
            repositoryCard.Margin = new Padding(0, 0, 8, 0);
            var tokenLine = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            tokenLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tokenLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            token.AccessibleName = "GitHub 个人访问令牌";
            var tokenFrame = Frame(token);
            tokenFrame.Dock = DockStyle.Fill;
            tokenFrame.Margin = new Padding(0, 0, 8, 0);
            tokenLine.Controls.Add(tokenFrame, 0, 0);
            tokenLine.Controls.Add(reveal, 1, 0);
            var tokenCard = SettingsCard("令牌档案", Field("当前档案", profiles), Field("GitHub 个人访问令牌", tokenLine),
                Row(Operation("保存档案", SaveToken), Operation("删除档案", ClearToken)),
                FullButton(Button("GitHub 令牌设置", OpenTokens)),
                Line("令牌加密保存于本机，上传时会排除。", Muted));
            tokenCard.Margin = new Padding(8, 0, 0, 0);
            workspace.Controls.Add(repositoryCard, 0, 0);
            workspace.Controls.Add(tokenCard, 1, 0);
            scroll.Controls.Add(workspace);
            return scroll;
        }

        private TableLayoutPanel ListCard(string title, Control list, params Control[] toolbar)
        {
            var card = Card(title, toolbar.Length + 2);
            for (int i = 0; i < toolbar.Length; i++)
            {
                card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                card.Controls.Add(toolbar[i], 0, i + 1);
            }
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            list.Dock = DockStyle.Fill;
            list.Margin = new Padding(0, 5, 0, 0);
            card.Controls.Add(list, 0, toolbar.Length + 1);
            return card;
        }

        private TableLayoutPanel SettingsCard(string title, params Control[] fields)
        {
            var card = Card(title, 1);
            card.AutoSize = true;
            card.Dock = DockStyle.Top;
            foreach (Control field in fields) Append(card, field);
            return card;
        }

        private static void Append(TableLayoutPanel stack, Control child)
        {
            int row = stack.RowCount++;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(child, 0, row);
        }

        private TableLayoutPanel Card(string title, int rows)
        {
            var card = new WorkspaceCard { ColumnCount = 1, RowCount = rows, Dock = DockStyle.Fill, Outline = Divider };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.BackColor = Surface;
            card.Padding = new Padding(20, 17, 20, 20);
            card.Margin = Padding.Empty;
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font(Font.FontFamily, 13F, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, 9) }, 0, 0);
            return card;
        }

        private static TableLayoutPanel Stack(int rows)
        {
            var stack = new TableLayoutPanel { ColumnCount = 1, RowCount = rows, Dock = DockStyle.Fill };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return stack;
        }

        private static Control Columns(Control left, Control right)
        {
            var columns = new TableLayoutPanel { ColumnCount = 2, RowCount = 1 };
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 378));
            columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.Margin = new Padding(0, 0, 16, 0);
            var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            scroll.Controls.Add(right);
            columns.Controls.Add(left, 0, 0);
            columns.Controls.Add(scroll, 1, 0);
            return columns;
        }

        private static Label Line(string text, Color color)
        {
            return new Label { Text = text, ForeColor = color, AutoSize = false, AutoEllipsis = true,
                Dock = DockStyle.Fill, Height = 24, Margin = new Padding(0, 3, 0, 0) };
        }

        private static Control Field(string title, Control input)
        {
            var field = Stack(2);
            field.AutoSize = true;
            field.Margin = new Padding(0, 0, 0, 12);
            field.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            field.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            field.Controls.Add(new Label { Text = title, ForeColor = Muted, AutoSize = true, Margin = new Padding(0, 0, 0, 4) }, 0, 0);
            if (input.AccessibleName == null) input.AccessibleName = title;
            var textBox = input as TextBox;
            if (textBox != null) input = Frame(textBox);
            input.Dock = DockStyle.Fill;
            input.Margin = Padding.Empty;
            field.Controls.Add(input, 0, 1);
            return field;
        }

        private static InputFrame Frame(TextBox input) { return new InputFrame(input, Divider, Accent, Tint); }

        private static Button FullButton(Button button)
        {
            button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            button.Margin = new Padding(0, 4, 0, 4);
            return button;
        }

        private static void ResizeColumns(ListView list, int flexible, params int[] widths)
        {
            list.SizeChanged += delegate
            {
                int remaining = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
                int next = 0;
                for (int i = 0; i < list.Columns.Count; i++)
                {
                    if (i == flexible) continue;
                    int width = widths[next++];
                    list.Columns[i].Width = width;
                    remaining -= width;
                }
                list.Columns[flexible].Width = Math.Max(100, remaining);
            };
        }
    }
}
