using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PortableGitHub
{
    internal sealed partial class MainWindow
    {
        private readonly TextBox comparePrefix = Box(200);
        private readonly CheckBox compareDifferencesOnly = Check("仅看差异", true);
        private readonly ListView compareList = List(false);
        private readonly Label compareSummary = Line("点击「开始对比」查看文件差异。", Muted);
        private readonly Label compareRef = Line("", Muted);
        private readonly Label compareSkipped = Line("", Muted);
        private RepositoryComparison compared;
        private List<ComparisonRow> visibleComparisonRows = new List<ComparisonRow>();

        private Control ComparisonPage()
        {
            compareList.AccessibleName = "本地与 GitHub 仓库的文件对比结果";
            compareList.VirtualMode = true;
            compareList.MultiSelect = false;
            compareList.Columns.Add("状态", 115);
            compareList.Columns.Add("相对路径", 430);
            ResizeColumns(compareList, 1, 115);
            compareList.RetrieveVirtualItem += delegate(object sender, RetrieveVirtualItemEventArgs args)
            {
                if (args.ItemIndex < 0 || args.ItemIndex >= visibleComparisonRows.Count)
                {
                    args.Item = new ListViewItem();
                    return;
                }
                ComparisonRow row = visibleComparisonRows[args.ItemIndex];
                var item = new ListViewItem(ComparisonLabel(row.Difference));
                if (row.Difference == RepositoryDifference.Different) item.ForeColor = AccentHover;
                if (row.Difference == RepositoryDifference.Unreadable) item.ForeColor = ErrorInk;
                item.SubItems.Add(row.Path);
                args.Item = item;
            };
            compareDifferencesOnly.CheckedChanged += delegate { ShowComparisonRows(); };
            comparePrefix.TextChanged += delegate { ClearComparison(); };
            token.TextChanged += delegate { ClearComparison(); };

            return Columns(ListCard("文件差异", compareList, compareSummary, compareRef),
                SettingsCard("对比范围", Field("仓库子目录（留空对比根目录）", comparePrefix),
                    Row(compareDifferencesOnly), FullButton(Operation("开始对比", CompareRepository, true)), compareSkipped));
        }

        private Task CompareRepository()
        {
            return WithScanCancellation(CompareRepository);
        }

        private async Task CompareRepository(CancellationToken cancellation)
        {
            ClearComparison();
            Target target = ReadTarget(false);
            string prefix;
            try { prefix = LocalFiles.Prefix(comparePrefix.Text); }
            catch (IOException ex) { throw Invalid(comparePrefix, ex.Message); }
            var result = await Task.Run(() =>
            {
                using (var github = target.Open(cancellation))
                {
                    string selectedBranch = target.ResolveBranch(github);
                    Snapshot snapshot = github.ReadBranch(selectedBranch);
                    return Tuple.Create(RepositoryComparison.Read(local, snapshot, prefix, Report, cancellation), selectedBranch, snapshot.Head);
                }
            });
            compared = result.Item1;
            string scope = prefix.Length == 0 ? "仓库根目录" : prefix;
            compareRef.Text = target.Name + "  ·  " + result.Item2 + "  ·  " + scope +
                (result.Item3 == null ? "  ·  空仓库" : "  ·  " + result.Item3.Substring(0, 8));
            compareSkipped.Text = compared.SkippedRemote > 0 ? "已略过 " + compared.SkippedRemote + " 个特殊文件或路径。" : "";
            compareSkipped.Visible = compared.SkippedRemote > 0;
            ShowComparisonRows();
            Report("仓库对比完成，共检查 " + compared.Rows.Count + " 个相对路径。");
        }

        private void ClearComparison()
        {
            compared = null;
            compareRef.Text = "";
            compareSkipped.Visible = false;
            ShowComparisonRows();
        }

        private void ShowComparisonRows()
        {
            visibleComparisonRows = compared == null ? new List<ComparisonRow>() :
                compared.Rows.Where(row => !compareDifferencesOnly.Checked ||
                    row.Difference != RepositoryDifference.Same).ToList();
            compareList.VirtualListSize = visibleComparisonRows.Count;
            compareList.Invalidate();
            if (compared == null)
            {
                compareSummary.Text = "点击「开始对比」查看文件差异。";
                return;
            }
            var counts = compared.Rows.ToLookup(row => row.Difference);
            compareSummary.Text = "仅本地 " + counts[RepositoryDifference.LocalOnly].Count() +
                "　仅仓库 " + counts[RepositoryDifference.RemoteOnly].Count() +
                "　内容不同 " + counts[RepositoryDifference.Different].Count() +
                "　相同 " + counts[RepositoryDifference.Same].Count() +
                (counts[RepositoryDifference.Unreadable].Any() ?
                    "　无法比较 " + counts[RepositoryDifference.Unreadable].Count() : "");
        }

        private static string ComparisonLabel(RepositoryDifference difference)
        {
            switch (difference)
            {
                case RepositoryDifference.LocalOnly: return "仅本地";
                case RepositoryDifference.RemoteOnly: return "仅仓库";
                case RepositoryDifference.Different: return "内容不同";
                case RepositoryDifference.Unreadable: return "无法比较";
                default: return "相同";
            }
        }
    }
}
