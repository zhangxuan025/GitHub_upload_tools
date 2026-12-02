using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PortableGitHub
{
    internal sealed class TokenStore
    {
        private const string FolderName = "GitHubFiles.Credentials";
        private const string FileName = "github-token.dpapi";
        private readonly string folder;
        private static readonly byte[] Header = Encoding.ASCII.GetBytes(UploadGuard.StateHeader);

        public TokenStore(string localAppData)
        {
            if (string.IsNullOrEmpty(localAppData) || !Path.IsPathRooted(localAppData))
                throw new IOException("找不到 Windows 本地应用数据目录。");
            folder = Path.Combine(localAppData, FolderName);
        }

        public static bool IsStorageName(string name)
        {
            return name.Equals(FolderName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(FileName, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(FileName + ".", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("githubfiles-local-", StringComparison.OrdinalIgnoreCase);
        }

        public string Load() { return Read(FileName, true); }
        public void Clear() { Delete(FileName); }
        public void Save(string token) { Write(FileName, token, true); }

        public string[] ProfileFiles()
        {
            CheckForLink(folder);
            if (!Directory.Exists(folder)) return new string[0];
            return Directory.GetFiles(folder, "githubfiles-local-profile-*.dpapi")
                .Where(path => Path.GetExtension(path).Equals(".dpapi", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName).ToArray();
        }

        public string Read(string name, bool protect = false)
        {
            string path = Path.Combine(folder, name);
            CheckPaths(path);
            if (!File.Exists(path)) return "";
            byte[] bytes = File.ReadAllBytes(path);
            bool marked = bytes.Length >= Header.Length && Header.SequenceEqual(bytes.Take(Header.Length));
            if (!protect && !marked) return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            byte[] ciphertext = marked ? bytes.Skip(Header.Length).ToArray() : bytes;
            byte[] plaintext = ProtectedData.Unprotect(ciphertext, null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plaintext); }
            finally { Array.Clear(plaintext, 0, plaintext.Length); }
        }

        public Tuple<long, long> Revision(string name)
        {
            string path = Path.Combine(folder, name);
            CheckPaths(path);
            var info = new FileInfo(path);
            return info.Exists ? Tuple.Create(info.Length, info.LastWriteTimeUtc.Ticks) : Tuple.Create(-1L, 0L);
        }

        public void Write(string name, string value, bool protect = false)
        {
            string path = Path.Combine(folder, name);
            CheckPaths(path);
            Directory.CreateDirectory(folder);
            CheckPaths(path);
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (protect)
            {
                byte[] plaintext = bytes;
                try { bytes = Header.Concat(ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser)).ToArray(); }
                finally { Array.Clear(plaintext, 0, plaintext.Length); }
            }

            string temporary = Path.Combine(folder, "githubfiles-local-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(bytes, 0, bytes.Length);
                CheckPaths(path);
                try { File.Move(temporary, path); }
                catch (IOException)
                {
                    if (!File.Exists(path)) throw;
                    File.Replace(temporary, path, null);
                }
            }
            finally { File.Delete(temporary); }
        }

        public void Delete(string name)
        {
            string path = Path.Combine(folder, name);
            CheckPaths(path);
            if (Directory.Exists(folder)) File.Delete(path);
        }

        private void CheckPaths(string path)
        {
            CheckForLink(folder);
            CheckForLink(path);
        }

        private static void CheckForLink(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("本机令牌存储路径包含链接或联接点。");
        }
    }
}
