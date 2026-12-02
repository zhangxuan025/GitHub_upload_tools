using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace PortableGitHub
{
    internal sealed class AccountProfile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string User { get; set; }
        public string Token { get; set; }
        public override string ToString()
        {
            return Id == "" ? Name : Name + " (" + User + ")";
        }
    }

    internal sealed class FolderSettings
    {
        public string Owner { get; set; }
        public string Repo { get; set; }
        public string Branch { get; set; }
        public string ProfileId { get; set; }
        public string UploadPrefix { get; set; }
        public string PullPrefix { get; set; }
        public bool Recurse { get; set; }
        public bool Hidden { get; set; }
    }

    internal sealed class FileStamp
    {
        public string Hash { get; set; }
        public long Size { get; set; }
        public long WriteUtcTicks { get; set; }
        public bool Hidden { get; set; }
    }

    internal sealed class FolderSnapshot
    {
        public Dictionary<string, FileStamp> Files { get; set; }
        public DateTime RecordedUtc { get; set; }

        public static bool InScope(string path, FileStamp stamp, bool recurse, bool hidden)
        {
            return (recurse || !path.Contains("/")) && (hidden || !stamp.Hidden);
        }

        public static FolderSnapshot Record(FolderSnapshot prior, IEnumerable<FileEntry> current, bool recurse, bool hidden)
        {
            var files = prior == null
                ? new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase)
                : prior.Files.Where(pair => !InScope(pair.Key, pair.Value, recurse, hidden))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            foreach (FileEntry file in current)
                files[file.Path] = Stamp(file);
            return new FolderSnapshot { Files = files, RecordedUtc = DateTime.UtcNow };
        }

        public static FileStamp Stamp(FileEntry file)
        {
            return new FileStamp { Hash = file.LocalHash, Size = file.Size, Hidden = file.LocalHidden,
                WriteUtcTicks = file.WriteUtcTicks };
        }

        public bool AttachTimestamps(IEnumerable<FileEntry> files)
        {
            bool updated = false;
            foreach (FileEntry file in files)
            {
                FileStamp old;
                if (file.LocalHash == null || !Files.TryGetValue(file.Path, out old) ||
                    old.WriteUtcTicks != 0 || old.Hash != file.LocalHash) continue;
                old.WriteUtcTicks = file.WriteUtcTicks;
                updated = true;
            }
            return updated;
        }

        public void Compare(List<FileEntry> current, bool recurse, bool hidden, bool complete, Func<string, bool> stillExists)
        {
            var previous = new Dictionary<string, FileStamp>(Files, StringComparer.OrdinalIgnoreCase);
            foreach (FileEntry file in current)
            {
                FileStamp old;
                if (file.LocalHash != null)
                {
                    file.Change = !previous.TryGetValue(file.Path, out old) ? LocalChange.Added :
                        old.Hash == file.LocalHash ? LocalChange.Unchanged : LocalChange.Modified;
                }
                previous.Remove(file.Path);
            }
            if (!complete) return;
            foreach (var missing in previous)
            {
                if (!InScope(missing.Key, missing.Value, recurse, hidden) || stillExists(missing.Key)) continue;
                current.Add(new FileEntry { Path = missing.Key, Size = missing.Value.Size, Change = LocalChange.Removed });
            }
        }
    }

    internal sealed class DesktopState
    {
        private readonly TokenStore store;
        private readonly string folderKey;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private Tuple<long, long> baselineRevision;
        private FolderSnapshot baselineCache;

        public DesktopState(string localAppData, string root)
        {
            store = new TokenStore(localAppData);
            string normalized = Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant();
            using (var sha = SHA256.Create())
                folderKey = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized))).Replace("-", "");
        }

        private string FolderFile(string kind) { return "githubfiles-local-" + kind + "-" + folderKey + ".json"; }
        private static string ProfileFile(string id) { return "githubfiles-local-profile-" + id + ".dpapi"; }

        public List<AccountProfile> Profiles(Action<string> onUnreadable)
        {
            var profiles = new List<AccountProfile>();
            foreach (string path in store.ProfileFiles())
            {
                try
                {
                    string data = store.Read(path, true);
                    if (data.Length == 0) continue;
                    AccountProfile value = json.Deserialize<AccountProfile>(data);
                    Guid id;
                    if (value == null || !Guid.TryParseExact(value.Id, "N", out id) ||
                        !path.Equals(ProfileFile(value.Id), StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrEmpty(value.User) || string.IsNullOrEmpty(value.Name) || string.IsNullOrEmpty(value.Token))
                        throw new IOException("账号档案格式无效。");
                    profiles.Add(value);
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException ||
                        ex is ArgumentException || ex is InvalidOperationException)) throw;
                    onUnreadable("有一个保存的令牌档案无法读取。");
                }
            }
            return profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(profile => profile.User, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public void SaveProfile(AccountProfile value) { store.Write(ProfileFile(value.Id), json.Serialize(value), true); }
        public void DeleteProfile(string id) { store.Delete(ProfileFile(id)); }
        public string LegacyToken() { return store.Load(); }
        public void DeleteLegacyToken() { store.Clear(); }

        public IEnumerable<string> SavedTokens()
        {
            var profiles = Profiles(message => { throw new IOException(message + " 已暂停上传检查。"); });
            return profiles.Select(profile => profile.Token).Concat(new[] { LegacyToken() });
        }

        public FolderSettings LoadSettings()
        {
            string data = store.Read(FolderFile("settings"));
            return data.Length == 0 ? null : json.Deserialize<FolderSettings>(data);
        }

        public void SaveSettings(FolderSettings value) { store.Write(FolderFile("settings"), json.Serialize(value), true); }

        public FolderSnapshot LoadSnapshot()
        {
            string file = FolderFile("baseline");
            Tuple<long, long> revision = store.Revision(file);
            if (revision.Equals(baselineRevision)) return baselineCache;
            string data = store.Read(file);
            if (data.Length == 0) return null;
            FolderSnapshot snapshot = json.Deserialize<FolderSnapshot>(data);
            if (snapshot == null || snapshot.Files == null || snapshot.Files.Any(pair => pair.Value == null))
                throw new IOException("本地文件对照格式无效。");
            if (revision.Equals(store.Revision(file)))
            {
                baselineRevision = revision;
                baselineCache = snapshot;
            }
            return snapshot;
        }

        public void SaveSnapshot(FolderSnapshot value)
        {
            store.Write(FolderFile("baseline"), json.Serialize(value), true);
            baselineRevision = null;
            baselineCache = null;
        }
    }
}
