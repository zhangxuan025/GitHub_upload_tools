using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace PortableGitHub
{
    internal sealed class FileEntry
    {
        public string Path, Sha, Mode, Type;
        public long Size;
        public string LocalHash;
        public long WriteUtcTicks;
        public bool LocalHidden;
        public LocalChange Change;
        public bool Regular { get { return Mode == "100644" || Mode == "100755"; } }
    }

    internal enum LocalChange { Unchanged, Added, Modified, Removed, Unreadable, NoBaseline }

    internal sealed class LocalFiles
    {
        private readonly string root, executable;
        private static readonly Regex Device = new Regex(
            @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ToolFile = new Regex(@"^GitHubFiles(?:-v[0-9]+)?\.exe$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

        public LocalFiles(string root, string executable)
        {
            this.root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            this.executable = Path.GetFullPath(executable);
        }

        public static string Prefix(string value)
        {
            string path = value.Trim().Replace('\\', '/');
            if (path.StartsWith("/", StringComparison.Ordinal))
                throw new IOException("目标目录须填写相对路径。");
            return SafeRelative(path.TrimEnd('/'), true);
        }

        public static string SafeRelative(string path, bool allowEmpty = false)
        {
            if (allowEmpty && path.Length == 0) return path;
            foreach (string part in path.Split('/'))
            {
                if (!SafeName(part))
                    throw new IOException("此路径无法在 Windows 中安全处理：" + path);
            }
            return path;
        }

        private static bool SafeName(string name)
        {
            if (name.Length == 0 || name[name.Length - 1] == '.' || name[name.Length - 1] == ' ' ||
                name.IndexOfAny(InvalidNameChars) >= 0 || name.IndexOf('~') >= 0 ||
                name.Equals(".git", StringComparison.OrdinalIgnoreCase) || TokenStore.IsStorageName(name)) return false;
            int extension = name.IndexOf('.');
            return !Device.IsMatch((extension < 0 ? name : name.Substring(0, extension)).TrimEnd());
        }

        public static string Join(string prefix, string path)
        {
            return prefix.Length == 0 ? path : prefix + "/" + path;
        }

        public string ScopePath(string relative)
        {
            SafeRelative(relative);
            string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                full.Equals(executable, StringComparison.OrdinalIgnoreCase) || ToolFile.IsMatch(Path.GetFileName(full)))
                throw new IOException("路径超出操作范围或指向本工具：" + relative);
            return full;
        }

        public string Resolve(string relative)
        {
            string full = ScopePath(relative);
            // Inspect every component before opening or creating a file.
            string current = root;
            foreach (string part in relative.Split('/'))
            {
                current = Path.Combine(current, part);
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("已跳过链接或联接点：" + relative);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return full;
        }

        public List<FileEntry> Scan(bool recurse, bool hidden, Action<string> report, bool fingerprint = false,
            IDictionary<string, FileStamp> cached = null, CancellationToken cancellation = default(CancellationToken),
            Action<int> reportCount = null)
        {
            using (SHA256 sha = fingerprint ? SHA256.Create() : null)
                return ScanEntries(recurse, hidden, report, sha, cached, cancellation, reportCount);
        }

        private List<FileEntry> ScanEntries(bool recurse, bool hidden, Action<string> report, SHA256 sha,
            IDictionary<string, FileStamp> cached, CancellationToken cancellation, Action<int> reportCount)
        {
            var result = new List<FileEntry>();
            byte[] buffer = sha == null ? null : new byte[65536];
            var pending = new Stack<Tuple<string, bool>>();
            pending.Push(Tuple.Create("", false));
            while (pending.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var current = pending.Pop();
                string folder = current.Item1;
                try
                {
                    string directory = folder.Length == 0 ? root : Resolve(folder);
                    foreach (FileSystemInfo info in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string name = info.Name;
                        string relative = Join(folder, name);
                        if (!SafeName(name) || info.FullName.Equals(executable, StringComparison.OrdinalIgnoreCase) ||
                            ToolFile.IsMatch(name)) continue;
                        try
                        {
                            FileAttributes attributes = info.Attributes;
                            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                            bool isHidden = current.Item2 || (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ||
                                name.StartsWith(".", StringComparison.Ordinal);
                            if (!hidden && isHidden) continue;
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (recurse) pending.Push(Tuple.Create(relative, isHidden));
                            }
                            else
                            {
                                var fileInfo = (FileInfo)info;
                                var entry = new FileEntry { Path = relative, Size = fileInfo.Length, LocalHidden = isHidden,
                                    WriteUtcTicks = fileInfo.LastWriteTimeUtc.Ticks };
                                result.Add(entry);
                                if (reportCount != null && result.Count % 128 == 0) reportCount(result.Count);
                                if (sha == null) continue;
                                entry.Change = LocalChange.Unreadable;
                                FileStamp previous;
                                if (cached != null && cached.TryGetValue(relative, out previous) &&
                                    previous.WriteUtcTicks != 0 && previous.WriteUtcTicks == entry.WriteUtcTicks &&
                                    previous.Size == entry.Size && previous.Hash != null)
                                {
                                    entry.LocalHash = previous.Hash;
                                }
                                else Fingerprint(entry, fileInfo, cancellation, sha, buffer);
                                entry.Change = LocalChange.Unchanged;
                            }
                        }
                        catch (IOException ex) { report(ex.Message); }
                        catch (UnauthorizedAccessException ex) { report(ex.Message); }
                    }
                }
                catch (IOException ex) { report(ex.Message); }
                catch (UnauthorizedAccessException ex) { report(ex.Message); }
            }
            return result;
        }

        private static void Fingerprint(FileEntry entry, FileInfo fileInfo, CancellationToken cancellation,
            SHA256 sha, byte[] buffer)
        {
            using (var stream = new FileStream(fileInfo.FullName, FileMode.Open, FileAccess.Read,
                FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                sha.Initialize();
                // Refresh once with the stream open so cached metadata describes the bytes we actually read.
                fileInfo.Refresh();
                if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("已跳过链接或联接点：" + entry.Path);
                entry.WriteUtcTicks = fileInfo.LastWriteTimeUtc.Ticks;
                entry.Size = stream.Length;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                entry.LocalHash = Convert.ToBase64String(sha.Hash);
            }
        }

        public bool Write(string relative, bool overwrite, Action<Stream> download)
        {
            string full = Resolve(relative);
            if (!overwrite && File.Exists(full)) return false;
            if (Directory.Exists(full)) throw new IOException("目标已经是文件夹：" + relative);
            string parent = Path.GetDirectoryName(full);
            Directory.CreateDirectory(parent);
            Resolve(relative);
            string temporary = Path.Combine(parent, ".github-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    download(stream);
                Resolve(relative);
                if (File.Exists(full))
                {
                    if (!overwrite) return false;
                    File.Replace(temporary, full, null);
                }
                else File.Move(temporary, full);
                return true;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public bool Exists(string relative)
        {
            try { return File.Exists(Resolve(relative)); }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }
    }
}
