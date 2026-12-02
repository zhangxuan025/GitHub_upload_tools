using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PortableGitHub
{
    internal enum RepositoryDifference { Different, LocalOnly, RemoteOnly, Unreadable, Same }

    internal sealed class ComparisonRow
    {
        public string Path;
        public RepositoryDifference Difference;
    }

    internal sealed class RepositoryComparison
    {
        public readonly List<ComparisonRow> Rows = new List<ComparisonRow>();
        public int SkippedRemote { get; private set; }

        public static RepositoryComparison Read(LocalFiles local, Snapshot snapshot, string prefix, Action<string> report,
            CancellationToken cancellation = default(CancellationToken))
        {
            var result = new RepositoryComparison();
            if (prefix.Length != 0 && snapshot.Files.ContainsKey(prefix) && snapshot.Files[prefix].Type != "tree")
                throw new IOException("远程路径是文件。请选择仓库中的子目录。");
            string remotePrefix = prefix.Length == 0 ? "" : prefix + "/";
            var remaining = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
            foreach (FileEntry entry in snapshot.Files.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.Type == "tree" || !entry.Path.StartsWith(remotePrefix, StringComparison.Ordinal)) continue;
                string relative = entry.Path.Substring(remotePrefix.Length);
                if (!entry.Regular) { result.SkippedRemote++; continue; }
                try
                {
                    local.ScopePath(relative);
                    remaining.Add(relative, entry);
                }
                catch (IOException) { result.SkippedRemote++; }
            }

            int problems = 0;
            Action<string> reportProblem = message => { if (++problems <= 8) report(message); };
            var localFiles = local.Scan(true, true, reportProblem, cancellation: cancellation);
            bool complete = problems == 0;
            byte[] buffer = new byte[65536];
            foreach (FileEntry file in localFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                FileEntry remote;
                var row = new ComparisonRow { Path = file.Path, Difference = RepositoryDifference.LocalOnly };
                if (remaining.TryGetValue(file.Path, out remote))
                {
                    remaining.Remove(file.Path);
                    try
                    {
                        using (var stream = new FileStream(local.Resolve(file.Path), FileMode.Open, FileAccess.Read,
                            FileShare.Read, 65536, FileOptions.SequentialScan))
                        {
                            row.Difference = stream.Length == remote.Size && GitHub.BlobSha(stream, cancellation, buffer) == remote.Sha
                                ? RepositoryDifference.Same : RepositoryDifference.Different;
                        }
                    }
                    catch (IOException ex) { row.Difference = RepositoryDifference.Unreadable; reportProblem(ex.Message); }
                    catch (UnauthorizedAccessException ex) { row.Difference = RepositoryDifference.Unreadable; reportProblem(ex.Message); }
                }
                result.Rows.Add(row);
            }
            foreach (string path in remaining.Keys)
                result.Rows.Add(new ComparisonRow { Path = path, Difference = complete ?
                    RepositoryDifference.RemoteOnly : RepositoryDifference.Unreadable });
            if (problems > 8) report("另有 " + (problems - 8) + " 个目录或文件无法读取。");
            result.Rows.Sort((a, b) => a.Difference != b.Difference ? a.Difference.CompareTo(b.Difference) :
                StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
            return result;
        }
    }
}
