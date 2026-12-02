using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PortableGitHub
{
    internal sealed class FileEntry
    {
        public string Path, Sha, Mode, Type;
        public long Size;
        public string LocalHash;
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
                if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    part.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    TokenStore.IsStorageName(part) ||
                    Device.IsMatch(part.Split('.')[0].TrimEnd()) || part.IndexOf('~') >= 0)
                    throw new IOException("此路径无法在 Windows 中安全处理：" + path);
            }
            return path;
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

        public List<FileEntry> Scan(bool recurse, bool hidden, Action<string> report, bool fingerprint = false)
        {
            var result = new List<FileEntry>();
            var pending = new Stack<Tuple<string, bool>>();
            pending.Push(Tuple.Create("", false));
            while (pending.Count != 0)
            {
                var current = pending.Pop();
                string folder = current.Item1;
                try
                {
                    string directory = folder.Length == 0 ? root : Resolve(folder);
                    foreach (string item in Directory.EnumerateFileSystemEntries(directory))
                    {
                        string name = Path.GetFileName(item);
                        string relative = Join(folder, name);
                        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                            TokenStore.IsStorageName(name) ||
                            item.Equals(executable, StringComparison.OrdinalIgnoreCase) || ToolFile.IsMatch(name)) continue;
                        try
                        {
                            SafeRelative(relative);
                            FileAttributes attributes = File.GetAttributes(item);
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
                                var entry = new FileEntry { Path = relative, Size = new FileInfo(item).Length, LocalHidden = isHidden };
                                result.Add(entry);
                                if (!fingerprint) continue;
                                entry.Change = LocalChange.Unreadable;
                                using (var stream = new FileStream(Resolve(relative), FileMode.Open, FileAccess.Read,
                                    FileShare.Read, 65536, FileOptions.SequentialScan))
                                using (var sha = SHA256.Create())
                                {
                                    entry.Size = stream.Length;
                                    entry.LocalHash = Convert.ToBase64String(sha.ComputeHash(stream));
                                    entry.Change = LocalChange.Unchanged;
                                }
                            }
                        }
                        catch (IOException ex) { report(ex.Message); }
                        catch (UnauthorizedAccessException ex) { report(ex.Message); }
                    }
                }
                catch (IOException ex) { report(ex.Message); }
                catch (UnauthorizedAccessException ex) { report(ex.Message); }
            }
            return result.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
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
