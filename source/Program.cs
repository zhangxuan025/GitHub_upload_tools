using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PortableGitHub
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainWindow());
        }
    }

    internal sealed class MainWindow : Form
    {
        private static readonly Color Ink = Color.FromArgb(24, 43, 58);
        private static readonly Color Accent = Color.FromArgb(0, 101, 91);
        private readonly TableLayoutPanel layout = new TableLayoutPanel();
        private readonly TextBox owner = Box(155), repo = Box(215), branch = Box(175), token = Box(185);
        private readonly ComboBox profiles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 190, DropDownWidth = 300, Margin = new Padding(3, 4, 7, 4), AccessibleName = "已保存的令牌档案" };
        private readonly TextBox description = Box(390), uploadPrefix = Box(180), pullPrefix = Box(180);
        private readonly TextBox commitMessage = Box(410), revertMessage = Box(410);
        private readonly CheckBox create = Check("创建个人仓库"), publicRepo = Check("公开");
        private readonly CheckBox recurse = Check("扫描子目录", true), hidden = Check("显示隐藏文件");
        private readonly CheckBox onlyChanged = Check("只看变更");
        private readonly CheckBox newBranch = Check("新建分支（基于默认分支）"), onlyNew = Check("仅上传新增文件");
        private readonly CheckBox overwrite = Check("覆盖已存在文件");
        private readonly ListView remoteList = List(), historyList = List(false);
        private readonly FileTree localTree = new FileTree();
        private readonly Label comparison = Label("正在读取本地文件");
        private List<FileEntry> scannedFiles = new List<FileEntry>();
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, BackColor = Color.White };
        private readonly Label status = new Label { AutoSize = true, ForeColor = Accent };
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly LocalFiles local;
        private readonly string root;
        private DesktopState desktopState;
        private Button reveal;
        private string loadedProfileUser;
        private string loadedRemoteKey, loadedHistoryKey, loadedRemoteBranch, loadedHistoryBranch;
        private bool busy, settingProfile, legacyLoaded;

        internal MainWindow()
        {
            Text = "GitHub 文件工具";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1030, 730);
            MinimumSize = new Size(970, 620);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(243, 247, 247);
            ForeColor = Ink;
            Font = new Font("Microsoft YaHei UI", 9F);
            root = AppDomain.CurrentDomain.BaseDirectory;
            local = new LocalFiles(root, Application.ExecutablePath);

            token.UseSystemPasswordChar = true;
            reveal = Button("显示", false);
            reveal.Click += delegate
            {
                token.UseSystemPasswordChar = !token.UseSystemPasswordChar;
                reveal.Text = token.UseSystemPasswordChar ? "显示" : "隐藏";
            };
            profiles.SelectedIndexChanged += delegate
            {
                if (settingProfile) return;
                ApplyProfile(profiles.SelectedItem as AccountProfile, false);
            };
            profiles.DropDown += delegate
            {
                TryLocalAction(() => RefreshProfiles(SelectedProfileId(), false), "无法刷新本机令牌档案");
            };
            commitMessage.Multiline = revertMessage.Multiline = true;
            commitMessage.Height = revertMessage.Height = 45;
            commitMessage.ScrollBars = revertMessage.ScrollBars = ScrollBars.Vertical;
            var createButton = Operation("仅创建仓库", CreateOnly);
            description.Enabled = publicRepo.Enabled = createButton.Enabled = false;
            create.CheckedChanged += delegate { description.Enabled = publicRepo.Enabled = createButton.Enabled = create.Checked; };
            newBranch.CheckedChanged += delegate { if (newBranch.Checked) branch.Focus(); };

            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(18, 12, 18, 12);
            layout.ColumnCount = 1;
            layout.RowCount = 8;
            for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));

            var heading = new Label { Text = "GitHub 文件工具", AutoSize = true,
                Font = new Font(Font.FontFamily, 18F, FontStyle.Bold), Margin = new Padding(3, 0, 0, 4) };
            var location = Label("工作目录  " + root);
            location.AutoEllipsis = true;
            location.AutoSize = false;
            location.Dock = DockStyle.Fill;
            location.Height = 24;
            layout.Controls.Add(heading, 0, 0);
            layout.Controls.Add(location, 0, 1);
            layout.Controls.Add(Row(Label("用户名 / 所有者"), owner, Label("仓库名（必填）"), repo,
                Label("分支（留空用默认分支）"), branch), 0, 2);
            layout.Controls.Add(Row(Label("令牌档案"), profiles, Label("令牌"), token, reveal,
                Operation("保存档案", SaveToken), Operation("删除档案", ClearToken), Button("GitHub 令牌设置", OpenTokens)), 0, 3);
            layout.Controls.Add(Row(create, publicRepo, Label("仓库简介"), description, createButton), 0, 4);
            layout.Controls.Add(tabs, 0, 5);

            var footer = Row(status);
            layout.Controls.Add(footer, 0, 6);
            layout.Controls.Add(log, 0, 7);
            Controls.Add(layout);
            BuildTabs();
            status.Text = "就绪";
            Shown += async delegate
            {
                TryLocalAction(LoadContext, "无法读取本机设置");
                await Run(Scan);
            };
            FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (busy)
                {
                    args.Cancel = true;
                    MessageBox.Show(this, "当前操作正在进行，请等待完成。", Text);
                    return;
                }
                TryLocalAction(SaveContext, "无法保存目录设置");
            };
        }

        private void BuildTabs()
        {
            remoteList.Columns.Add("仓库相对路径", 650);
            remoteList.Columns.Add("大小", 125);
            historyList.MultiSelect = false;
            historyList.Columns.Add("提交", 95);
            historyList.Columns.Add("时间", 162);
            historyList.Columns.Add("提交说明", 650);

            onlyChanged.CheckedChanged += delegate { ShowLocalTree(); };
            AddTab("上传", localTree,
                Row(Operation("扫描本地", Scan), recurse, hidden, onlyChanged,
                    Button("全选", () => localTree.Mark(true, false)), Button("勾选变更", () => localTree.Mark(true, true)),
                    Button("清空选择", () => localTree.Mark(false, false))),
                Row(Operation("记录当前状态", RecordBaseline), comparison),
                Row(Label("仓库目标子目录"), uploadPrefix, newBranch, onlyNew),
                Row(Label("提交说明"), commitMessage, Operation("上传所选文件", Upload, true)));
            AddTab("拉取", remoteList,
                Row(Operation("读取远程文件", LoadRemote), Button("全选", () => Mark(remoteList, true)),
                    Button("清空选择", () => Mark(remoteList, false))),
                Row(Label("本地目标子目录"), pullPrefix, overwrite, Operation("拉取所选文件", Pull, true)));
            AddTab("历史与回退", historyList,
                Row(Operation("读取最近 30 条提交", LoadHistory), Label("选中一条提交查看完整说明")),
                Row(Label("回退提交说明"), revertMessage, Operation("预览并回退", Revert, true)));
            historyList.SelectedIndexChanged += delegate
            {
                if (historyList.SelectedItems.Count == 0) return;
                var commit = (CommitEntry)historyList.SelectedItems[0].Tag;
                Report(commit.Sha + Environment.NewLine + commit.Message);
            };
        }

        private void AddTab(string title, Control content, params Control[] rows)
        {
            var tab = new TabPage(title) { BackColor = Color.White, Padding = new Padding(9) };
            var table = new TableLayoutPanel { ColumnCount = 1, RowCount = rows.Length + 1, Dock = DockStyle.Fill };
            for (int i = 0; i < rows.Length; i++)
            {
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                table.Controls.Add(rows[i], 0, i);
            }
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            table.Controls.Add(content, 0, rows.Length);
            tab.Controls.Add(table);
            tabs.TabPages.Add(tab);
        }

        private async Task Run(Func<Task> operation)
        {
            if (busy) return;
            busy = true;
            layout.Enabled = false;
            status.Text = "处理中…";
            UseWaitCursor = true;
            try
            {
                await operation();
                status.Text = "就绪";
            }
            catch (Exception ex)
            {
                status.Text = "操作未完成";
                string error = ex is IOException ? ex.Message : ex.GetBaseException().Message;
                Report(error);
                MessageBox.Show(this, error, "操作未完成", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                busy = false;
                layout.Enabled = true;
                UseWaitCursor = false;
            }
        }

        private void Report(string message)
        {
            if (InvokeRequired)
            {
                Invoke(new Action<string>(Report), message);
                return;
            }
            log.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
        }

        private bool Confirm(string message)
        {
            return MessageBox.Show(this, message, "确认操作", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }

        private sealed class Target
        {
            public string Owner, Repo, Branch, Token;
            public string Name { get { return Owner + "/" + Repo; } }
            public string Key { get { return Name + "\n" + Branch; } }
            public GitHub Open() { return new GitHub(Owner, Repo, Token); }
            public string ResolveBranch(GitHub github) { return Branch.Length == 0 ? github.DefaultBranch() : Branch; }
        }

        private Target ReadTarget(bool write)
        {
            var target = new Target { Owner = owner.Text.Trim(), Repo = repo.Text.Trim(),
                Branch = branch.Text.Trim(), Token = token.Text.Trim() };
            if (target.Owner.Length == 0)
                throw new IOException("请填写 GitHub 用户名或仓库所有者。");
            if (!Regex.IsMatch(target.Owner, @"^[a-zA-Z0-9]+(-[a-zA-Z0-9]+)*$"))
                throw new IOException("GitHub 所有者请填写账号名，例如 octocat。");
            if (target.Repo.Length == 0)
                throw new IOException("请填写仓库名，例如 my-project。新建公开仓库同样需要仓库名。");
            if (!Regex.IsMatch(target.Repo, @"^[a-zA-Z0-9_.-]{1,100}$") ||
                target.Repo == "." || target.Repo == ".." || target.Repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                throw new IOException("仓库名最多 100 个字符，可以使用英文字母、数字、点、连字符和下划线。");
            if (target.Branch.Length != 0 && !ValidBranch(target.Branch))
                throw new IOException("请输入有效的 Git 分支名。");
            if (write && target.Token.Length == 0)
                throw new IOException("写入 GitHub 需要个人访问令牌。");
            return target;
        }

        private static bool ValidBranch(string value)
        {
            return value != "HEAD" && !value.StartsWith("-") && !value.EndsWith(".") &&
                !value.Contains("..") && !value.Contains("@{") &&
                !Regex.IsMatch(value, @"[\x00-\x20\x7F~^:?*\[\\]") &&
                value.Split('/').All(part => part.Length > 0 && !part.StartsWith(".") &&
                    !part.EndsWith(".lock", StringComparison.Ordinal));
        }

        private async Task Scan()
        {
            await ScanLocal(false);
        }

        private async Task RecordBaseline()
        {
            if (Confirm("将当前扫描范围内的文件记为新的对照状态？"))
                await ScanLocal(true);
        }

        private async Task ScanLocal(bool record)
        {
            bool includeChildren = recurse.Checked, includeHidden = hidden.Checked;
            var result = await Task.Run(() =>
            {
                bool complete = true;
                List<FileEntry> files = local.Scan(includeChildren, includeHidden, message =>
                {
                    complete = false;
                    Report(message);
                }, true);
                FolderSnapshot baseline = null;
                if (desktopState != null)
                {
                    bool loaded = false;
                    TryLocalAction(() =>
                    {
                        baseline = desktopState.LoadSnapshot();
                        loaded = true;
                    }, "无法读取对照状态");
                    if (complete && (record || (loaded && baseline == null)))
                    {
                        TryLocalAction(() =>
                        {
                            var updated = FolderSnapshot.Record(baseline, files, includeChildren, includeHidden);
                            desktopState.SaveSnapshot(updated);
                            baseline = updated;
                        }, "无法保存对照状态");
                    }
                }
                if (baseline != null) baseline.Compare(files, includeChildren, includeHidden, complete, local.Exists);
                else foreach (FileEntry file in files)
                    if (file.Change == LocalChange.Unchanged) file.Change = LocalChange.NoBaseline;
                if (!complete && record) Report("本次有文件未能读取，保留原有对照状态。");
                return Tuple.Create(files, baseline, complete);
            });
            scannedFiles = result.Item1.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
            ShowLocalTree();
            int added = scannedFiles.Count(file => file.Change == LocalChange.Added);
            int modified = scannedFiles.Count(file => file.Change == LocalChange.Modified);
            int removed = scannedFiles.Count(file => file.Change == LocalChange.Removed);
            comparison.Text = result.Item2 == null ? "尚无对照记录" :
                "对照 " + result.Item2.RecordedUtc.ToLocalTime().ToString("MM-dd HH:mm") +
                "   新增 " + added + "  修改 " + modified + "  删除 " + removed;
            if (!result.Item3) comparison.Text += "  •  扫描不完整";
            Report("找到 " + (scannedFiles.Count - removed) + " 个本地文件。");
        }

        private void ShowLocalTree()
        {
            var selected = new HashSet<string>(localTree.SelectedFiles().Select(file => file.Path), StringComparer.OrdinalIgnoreCase);
            localTree.Fill(scannedFiles, onlyChanged.Checked, selected);
        }

        private async Task CreateOnly()
        {
            Target target = ReadTarget(true);
            string info = description.Text.Trim();
            bool isPrivate = !publicRepo.Checked;
            if (!Confirm("创建" + (isPrivate ? "私有" : "公开") + "仓库 " + target.Name + "？\nGitHub 会用 README 初始化仓库。")) return;
            using (var github = target.Open()) await CreateRepository(github, target, info, isPrivate);
        }

        private async Task<string> CreateRepository(GitHub github, Target target, string info, bool isPrivate)
        {
            string defaultBranch;
            try { defaultBranch = await Task.Run(() => github.Create(target.Owner, target.Repo, info, isPrivate)); }
            catch (ApiException ex)
            {
                string hint = ex.Status == 422
                    ? "\n如果 GitHub 已存在同名仓库，取消「创建个人仓库」后直接上传。"
                    : "\n请检查令牌是否有效，以及是否有创建个人仓库的权限。";
                throw new IOException("创建仓库失败。\n" + ex.Message + hint, ex);
            }
            create.Checked = false;
            Report("已创建 " + target.Name + (defaultBranch.Length == 0 ? "。" : "，默认分支为 " + defaultBranch + "。"));
            return defaultBranch;
        }

        private static async Task<Snapshot> PrepareUpload(GitHub github, string destination, string defaultBranch,
            bool newBranch, bool justCreated)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Snapshot snapshot = await Task.Run(() => github.PrepareUpload(destination, defaultBranch, newBranch));
                    if (!justCreated || snapshot.Head != null || attempt == 3) return snapshot;
                }
                catch (ApiException ex)
                {
                    if (!justCreated || ex.Status != 404 || attempt == 3) throw;
                }
                await Task.Delay(500 * (attempt + 1));
            }
        }

        private async Task Upload()
        {
            Target target = ReadTarget(true);
            List<FileEntry> files = localTree.SelectedFiles();
            if (files.Count == 0) throw new IOException("请先勾选本次要上传的文件。");
            string message = commitMessage.Text.Trim();
            if (message.Length == 0) throw new IOException("请填写提交说明。");
            string prefix = LocalFiles.Prefix(uploadPrefix.Text), info = description.Text.Trim();
            bool createRepo = create.Checked, isPrivate = !publicRepo.Checked;
            bool makeBranch = newBranch.Checked, addOnly = onlyNew.Checked;
            if (makeBranch && target.Branch.Length == 0) throw new IOException("新建分支时请填写分支名。");
            await Task.Run(() =>
            {
                foreach (FileEntry file in files)
                    if (new FileInfo(local.Resolve(file.Path)).Length > GitHub.FileLimit)
                        throw new IOException("单文件超过 100 MiB：" + file.Path);
            });
            using (var github = target.Open())
            {
                string defaultBranch = "", destination = "", stage = "读取仓库";
                if (createRepo)
                {
                    string requestedBranch = target.Branch.Length == 0 ? "默认分支" : target.Branch;
                    if (!Confirm("创建" + (isPrivate ? "私有" : "公开") + "仓库 " + target.Name + " 并上传 " + files.Count +
                        " 个所选文件？\n目标分支  " + requestedBranch + "\n目标目录  " +
                        (prefix.Length == 0 ? "仓库根目录" : prefix) + "\nGitHub 会用 README 初始化仓库。")) return;
                    defaultBranch = await CreateRepository(github, target, info, isPrivate);
                }
                try
                {
                    if (defaultBranch.Length == 0) defaultBranch = await Task.Run(() => github.DefaultBranch());
                    destination = target.Branch.Length == 0 ? defaultBranch : target.Branch;
                    stage = "读取分支 " + destination;
                    if (createRepo && !makeBranch && destination != defaultBranch)
                        throw new IOException("新仓库的默认分支是 " + defaultBranch +
                            "。请留空「分支」后重试，或勾选「新建分支」来创建 " + destination + "。");
                    Snapshot snapshot = await PrepareUpload(github, destination, defaultBranch, makeBranch, createRepo);
                    string initialization = snapshot.Head == null ? "\n仓库为空，首个文件会单独提交以初始化仓库。" : "";
                    if (!createRepo && !Confirm("向 " + target.Name + " 的 " + destination + " 分支上传 " + files.Count + " 个所选文件？\n目标目录  " +
                        (prefix.Length == 0 ? "仓库根目录" : prefix) + initialization)) return;
                    stage = "提交文件到 " + destination;
                    await Task.Run(() => github.Upload(local, files, prefix, destination, defaultBranch, snapshot,
                        makeBranch, addOnly, message, Report));
                }
                catch (IOException ex)
                {
                    var api = ex as ApiException;
                    string hint = "";
                    if (api != null && (api.Status == 403 || api.Status == 404) &&
                        api.Message.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        hint = "\n请确认令牌已授权 " + target.Name + "，并启用 Contents → Read and write。";
                        if (!createRepo && destination.Length != 0 && stage.StartsWith("读取分支"))
                            hint += "\n也请核对分支是否存在。留空可使用默认分支。";
                    }
                    else if (api != null && api.Status == 401)
                        hint = "\n请检查令牌是否输错或已过期。";
                    throw new IOException((createRepo ? "仓库已创建，可以直接重试上传。\n" : "") +
                        stage + "失败。\n" + ex.Message + hint, ex);
                }
            }
        }

        private async Task LoadRemote()
        {
            Target target = ReadTarget(false);
            loadedRemoteKey = null;
            remoteList.Items.Clear();
            var result = await Task.Run(() =>
            {
                using (var github = target.Open())
                {
                    string resolved = target.ResolveBranch(github);
                    return Tuple.Create(resolved, github.ReadBranch(resolved));
                }
            });
            var files = new List<FileEntry>();
            int skipped = 0;
            foreach (FileEntry file in result.Item2.Files.Values.Where(item => item.Type != "tree"))
            {
                try
                {
                    LocalFiles.SafeRelative(file.Path);
                    if (!file.Regular) { skipped++; continue; }
                    files.Add(file);
                }
                catch (IOException) { skipped++; }
            }
            Fill(remoteList, files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase));
            loadedRemoteKey = target.Key;
            loadedRemoteBranch = result.Item1;
            Report(target.Name + " / " + result.Item1 + "  找到 " + files.Count + " 个可拉取文件。" +
                (skipped == 0 ? "" : " 跳过 " + skipped + " 个特殊文件或 Windows 不兼容路径。"));
        }

        private async Task Pull()
        {
            Target target = ReadTarget(false);
            if (target.Key != loadedRemoteKey) throw new IOException("请先读取当前仓库和分支的远程文件列表。");
            List<FileEntry> files = Selected(remoteList);
            if (files.Count == 0) throw new IOException("请先勾选要拉取的文件。");
            string prefix = LocalFiles.Prefix(pullPrefix.Text);
            bool replace = overwrite.Checked;
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileEntry file in files)
            {
                string path = LocalFiles.Join(prefix, file.Path);
                for (int i = path.Length; i >= 0; i = path.LastIndexOf('/', i - 1))
                {
                    string part = path.Substring(0, i);
                    string previous;
                    if (paths.TryGetValue(part, out previous) && previous != part)
                        throw new IOException("选择的远程路径在 Windows 上大小写冲突：" + previous + " / " + part);
                    paths[part] = part;
                    if (i == 0) break;
                }
            }
            if (!Confirm("从 " + target.Name + " 的 " + loadedRemoteBranch + " 分支拉取 " + files.Count + " 个所选文件？\n本地目标  " +
                (prefix.Length == 0 ? root : Path.Combine(root, prefix.Replace('/', '\\'))) +
                "\n已存在文件：" + (replace ? "覆盖" : "跳过"))) return;
            int saved = 0, skipped = 0, failed = 0;
            await Task.Run(() =>
            {
                using (var github = target.Open())
                {
                    foreach (FileEntry file in files)
                    {
                        try
                        {
                            if (local.Write(LocalFiles.Join(prefix, file.Path), replace, stream => github.Download(file, stream)))
                            {
                                saved++;
                                Report("已保存 " + file.Path);
                            }
                            else { skipped++; Report("已跳过已有文件 " + file.Path); }
                        }
                        catch (ApiException ex)
                        {
                            if (ex.Status == 401 || ex.Status == 403 || ex.Status == 429)
                            {
                                Report("拉取中断前已保存 " + saved + " 个文件，跳过 " + skipped + " 个。");
                                throw;
                            }
                            failed++;
                            Report("失败 " + file.Path + "  " + ex.Message);
                        }
                        catch (IOException ex) { failed++; Report("失败 " + file.Path + "  " + ex.Message); }
                        catch (UnauthorizedAccessException ex) { failed++; Report("失败 " + file.Path + "  " + ex.Message); }
                    }
                }
            });
            Report("拉取结果  保存 " + saved + "，跳过 " + skipped + "，失败 " + failed + "。");
            if (failed != 0) throw new IOException("部分文件拉取失败，请查看操作记录。");
            await Scan();
        }

        private async Task LoadHistory()
        {
            Target target = ReadTarget(false);
            loadedHistoryKey = null;
            historyList.Items.Clear();
            var result = await Task.Run(() =>
            {
                using (var github = target.Open())
                {
                    string resolved = target.ResolveBranch(github);
                    return Tuple.Create(resolved, github.History(resolved));
                }
            });
            foreach (CommitEntry commit in result.Item2)
            {
                DateTimeOffset date;
                var item = new ListViewItem(commit.Sha.Substring(0, 8)) { Tag = commit };
                item.SubItems.Add(DateTimeOffset.TryParse(commit.Date, out date) ?
                    date.LocalDateTime.ToString("yyyy-MM-dd HH:mm") : commit.Date);
                item.SubItems.Add(commit.Message.Split('\n')[0].TrimEnd());
                historyList.Items.Add(item);
            }
            loadedHistoryKey = target.Key;
            loadedHistoryBranch = result.Item1;
            Report(target.Name + " / " + result.Item1 + "  已读取 " + result.Item2.Count + " 条提交。");
        }

        private async Task Revert()
        {
            Target target = ReadTarget(true);
            if (target.Key != loadedHistoryKey || historyList.SelectedItems.Count != 1)
                throw new IOException("请读取当前仓库的历史并选中一条提交。");
            var commit = (CommitEntry)historyList.SelectedItems[0].Tag;
            string targetBranch = loadedHistoryBranch;
            string message = revertMessage.Text.Trim();
            if (message.Length == 0) message = "Revert " + commit.Sha.Substring(0, 8) + ": " + commit.Message.Split('\n')[0].TrimEnd();
            using (var github = target.Open())
            {
                RevertPlan plan = await Task.Run(() => github.PlanRevert(targetBranch, commit.Sha));
                if (plan.Paths.Count == 0) { Report("当前分支已经包含这些回退结果。"); return; }
                Report("回退预览 " + target.Name + " / " + targetBranch + Environment.NewLine + string.Join(Environment.NewLine, plan.Paths));
                string preview = string.Join("\n", plan.Paths.Take(8).Select(path =>
                    path.Length > 90 ? path.Substring(0, 87) + "…" : path));
                if (!Confirm("在 " + target.Name + " 的 " + targetBranch + " 分支添加回退提交？\n\n受影响文件 " +
                    plan.Paths.Count + " 个\n" + preview + (plan.Paths.Count > 8 ? "\n… 完整清单见操作记录" : ""))) return;
                string sha = await Task.Run(() => github.Revert(targetBranch, plan, message));
                Report("回退提交已推送 " + sha);
            }
            await LoadHistory();
        }

        private static void Fill(ListView list, IEnumerable<FileEntry> files, HashSet<string> prior = null)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (FileEntry file in files)
                {
                    var item = new ListViewItem(file.Path) { Tag = file, Checked = prior != null && prior.Contains(file.Path) };
                    item.SubItems.Add(file.Size < 1024 ? file.Size + " B" : (file.Size / 1024.0).ToString("N1") + " KiB");
                    list.Items.Add(item);
                }
            }
            finally { list.EndUpdate(); }
        }

        private static List<FileEntry> Selected(ListView list)
        {
            return list.CheckedItems.Cast<ListViewItem>().Select(item => (FileEntry)item.Tag).ToList();
        }

        private static void Mark(ListView list, bool value)
        {
            list.BeginUpdate();
            try { foreach (ListViewItem item in list.Items) item.Checked = value; }
            finally { list.EndUpdate(); }
        }

        private void OpenTokens()
        {
            try { System.Diagnostics.Process.Start("https://github.com/settings/personal-access-tokens"); }
            catch (Exception ex) { Report(ex.GetBaseException().Message); }
        }

        private void LoadContext()
        {
            desktopState = new DesktopState(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), root);
            FolderSettings settings = null;
            TryLocalAction(() => settings = desktopState.LoadSettings(), "无法读取目录设置");
            if (settings != null)
            {
                owner.Text = settings.Owner;
                repo.Text = settings.Repo;
                branch.Text = settings.Branch;
                uploadPrefix.Text = settings.UploadPrefix;
                pullPrefix.Text = settings.PullPrefix;
                recurse.Checked = settings.Recurse;
                hidden.Checked = settings.Hidden;
            }
            TryLocalAction(() => RefreshProfiles(settings == null ? null : settings.ProfileId, true), "无法读取令牌档案");
            if (SelectedProfileId().Length != 0 || (settings != null && !string.IsNullOrEmpty(settings.ProfileId))) return;
            TryLocalAction(() =>
            {
                string oldToken = desktopState.LegacyToken();
                if (oldToken.Length == 0) return;
                token.Text = oldToken;
                legacyLoaded = true;
                Report("已载入旧版保存的令牌。点击「保存档案」可为它补充用户名并在各目录复用。");
            }, "无法读取旧版令牌");
        }

        private void SaveContext()
        {
            if (desktopState == null) return;
            desktopState.SaveSettings(new FolderSettings
            {
                Owner = owner.Text.Trim(), Repo = repo.Text.Trim(), Branch = branch.Text.Trim(), ProfileId = SelectedProfileId(),
                UploadPrefix = uploadPrefix.Text.Trim(), PullPrefix = pullPrefix.Text.Trim(),
                Recurse = recurse.Checked, Hidden = hidden.Checked
            });
        }

        private string SelectedProfileId()
        {
            var profile = profiles.SelectedItem as AccountProfile;
            return profile == null ? "" : profile.Id;
        }

        private void RefreshProfiles(string preferred, bool loadToken)
        {
            if (desktopState == null) return;
            var old = profiles.SelectedItem as AccountProfile;
            List<AccountProfile> choices = desktopState.Profiles(Report);
            string wanted = preferred ?? (choices.Count == 1 ? choices[0].Id : "");
            choices.Insert(0, new AccountProfile { Id = "", Name = "临时输入（不保存）" });
            AccountProfile next = choices.FirstOrDefault(profile => profile.Id == wanted) ?? choices[0];
            settingProfile = true;
            try
            {
                var displayed = profiles.DataSource as List<AccountProfile>;
                if (loadToken || displayed == null || displayed.Count != choices.Count ||
                    !displayed.Zip(choices, (a, b) => a.Id == b.Id && a.Name == b.Name && a.User == b.User &&
                        a.Token == b.Token).All(same => same))
                {
                    profiles.DataSource = choices;
                    profiles.SelectedItem = next;
                }
            }
            finally { settingProfile = false; }
            if (loadToken || (old != null && old.Id.Length != 0 && old.Id != next.Id) ||
                (old != null && old.Id == next.Id && old.Token != next.Token && token.Text == old.Token))
                ApplyProfile(next, loadToken);
        }

        private void ApplyProfile(AccountProfile profile, bool preserveOwner)
        {
            if (profile == null) return;
            if (profile.Id.Length != 0 && (owner.Text.Trim().Length == 0 ||
                (!preserveOwner && owner.Text.Trim().Equals(loadedProfileUser, StringComparison.OrdinalIgnoreCase))))
                owner.Text = profile.User;
            token.Text = profile.Token ?? "";
            token.UseSystemPasswordChar = true;
            reveal.Text = "显示";
            if (profile.Id.Length != 0) loadedProfileUser = profile.User;
            legacyLoaded = false;
        }

        private void TryLocalAction(Action action, string message)
        {
            try { action(); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException ||
                    ex is System.Security.Cryptography.CryptographicException ||
                    ex is ArgumentException || ex is InvalidOperationException)) throw;
                Report(message + "。");
            }
        }

        private async Task SaveToken()
        {
            string value = token.Text.Trim();
            if (value.Length == 0) throw new IOException("请先输入 GitHub 令牌。");
            if (desktopState == null) throw new IOException("本机档案存储不可用。");
            var current = profiles.SelectedItem as AccountProfile;
            var profile = EditProfile(current, value);
            if (profile == null) return;
            var choices = await Task.Run(() => desktopState.Profiles(Report));
            var existing = choices.FirstOrDefault(item => item.User.Equals(profile.User, StringComparison.OrdinalIgnoreCase) &&
                item.Name.Equals(profile.Name, StringComparison.CurrentCultureIgnoreCase));
            if (existing != null && existing.Token != profile.Token &&
                !Confirm("替换「" + existing + "」的令牌？使用此档案的其他目录也会使用更新后的令牌。")) return;
            profile.Id = existing == null ? Guid.NewGuid().ToString("N") : existing.Id;
            bool migrateLegacy = legacyLoaded;
            await Task.Run(() =>
            {
                desktopState.SaveProfile(profile);
                if (migrateLegacy) desktopState.DeleteLegacyToken();
            });
            RefreshProfiles(profile.Id, true);
            SaveContext();
            Report("已加密保存档案「" + profile + "」。");
        }

        private async Task ClearToken()
        {
            if (desktopState == null) throw new IOException("本机档案存储不可用。");
            var selected = profiles.SelectedItem as AccountProfile;
            bool saved = selected != null && selected.Id.Length != 0;
            if (saved)
            {
                if (!Confirm("删除本机档案「" + selected + "」？其他目录也将无法再载入它。")) return;
                await Task.Run(() => desktopState.DeleteProfile(selected.Id));
            }
            else if (legacyLoaded)
            {
                if (!Confirm("删除本机保存的旧版令牌？")) return;
                await Task.Run(() => desktopState.DeleteLegacyToken());
                Report("已清除旧版令牌。");
            }
            RefreshProfiles("", true);
            SaveContext();
            if (saved) Report("已删除本机档案「" + selected + "」。");
        }

        private AccountProfile EditProfile(AccountProfile current, string value)
        {
            bool hasProfile = current != null && current.Id.Length != 0;
            using (var dialog = new Form
            {
                Text = "保存令牌档案", ClientSize = new Size(410, 134), Font = Font,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false
            })
            {
                var user = Box(230);
                var name = Box(230);
                user.Text = hasProfile ? current.User : owner.Text.Trim();
                name.Text = hasProfile ? current.Name : user.Text;
                var save = Button("保存", true);
                var cancel = Button("取消", false);
                cancel.DialogResult = DialogResult.Cancel;
                var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                    WrapContents = false, Padding = new Padding(12) };
                fields.Controls.Add(Row(Label("GitHub 用户名"), user));
                fields.Controls.Add(Row(Label("档案名称       "), name));
                fields.Controls.Add(Row(save, cancel));
                dialog.Controls.Add(fields);
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                save.Click += delegate
                {
                    if (!Regex.IsMatch(user.Text.Trim(), @"^[a-zA-Z0-9]+(-[a-zA-Z0-9]+)*$") || name.Text.Trim().Length == 0)
                        MessageBox.Show(dialog, "请填写 GitHub 用户名和档案名称。", dialog.Text);
                    else dialog.DialogResult = DialogResult.OK;
                };
                return dialog.ShowDialog(this) == DialogResult.OK ? new AccountProfile
                    { Name = name.Text.Trim(), User = user.Text.Trim(), Token = value } : null;
            }
        }

        private static ListView List(bool check = true)
        {
            return new ListView { View = View.Details, CheckBoxes = check, FullRowSelect = true, Dock = DockStyle.Fill,
                HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle };
        }

        private static TextBox Box(int width) { return new TextBox { Width = width, Margin = new Padding(3, 4, 10, 4) }; }
        private static Label Label(string text) { return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 4) }; }
        private static CheckBox Check(string text, bool value = false)
        {
            return new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(4, 6, 9, 4) };
        }

        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 1, 0, 1) };
            panel.Controls.AddRange(controls);
            return panel;
        }

        private Button Operation(string text, Func<Task> action, bool primary = false)
        {
            var button = Button(text, primary);
            button.Click += async delegate { await Run(action); };
            return button;
        }

        private Button Button(string text, Action action)
        {
            var button = Button(text, false);
            button.Click += delegate { action(); };
            return button;
        }

        private static Button Button(string text, bool primary)
        {
            var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8, 0, 8, 0), MinimumSize = new Size(0, 27), Margin = new Padding(3), FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink };
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(175, 190, 193);
            return button;
        }
    }
}
