using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace PortableGitHub
{
    internal sealed class ApiException : IOException
    {
        public readonly int Status;
        public ApiException(int status, string message) : base(message) { Status = status; }
    }

    internal sealed class Snapshot
    {
        public string Head, Tree;
        public Dictionary<string, FileEntry> Files;
    }

    internal sealed class CommitEntry
    {
        public string Sha, Message, Date;
    }

    internal sealed class RevertPlan
    {
        public string Head, Tree;
        public readonly List<Map> Changes = new List<Map>();
        public readonly List<string> Paths = new List<string>();
    }

    internal sealed class GitHub : IDisposable
    {
        public const int FileLimit = 100 * 1024 * 1024;
        private readonly HttpClient http;
        private readonly string token, repository;
        private readonly UploadGuard guard;
        private readonly CancellationToken cancellation;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public GitHub(string owner, string name, string token, HttpMessageHandler handler = null, UploadGuard guard = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            this.token = token;
            this.guard = guard ?? new UploadGuard(new[] { token });
            this.cancellation = cancellation;
            this.guard.Text(owner, "仓库所有者");
            this.guard.Text(name, "仓库名");
            repository = "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(name);
            http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            http.BaseAddress = new Uri("https://api.github.com");
            http.Timeout = TimeSpan.FromMinutes(4);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PortableGitHubFiles/1.0");
            http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2026-03-10");
            if (token.Length != 0)
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        public void Dispose() { http.Dispose(); }

        private HttpResponseMessage Request(string method, string path, object body, string accept)
        {
            guard.Text(Uri.UnescapeDataString(path), "请求路径");
            using (var request = new HttpRequestMessage(new HttpMethod(method), path))
            {
                request.Headers.Accept.ParseAdd(accept);
                if (body != null)
                    request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");
                var response = http.SendAsync(request, cancellation.CanBeCanceled ? HttpCompletionOption.ResponseContentRead :
                    HttpCompletionOption.ResponseHeadersRead, cancellation).GetAwaiter().GetResult();
                if (response.IsSuccessStatusCode) return response;
                using (response)
                {
                    string raw = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    string detail = "";
                    try
                    {
                        var error = json.DeserializeObject(raw) as Map;
                        if (error != null)
                        {
                            detail = Text(error, "message");
                            if (error.ContainsKey("errors")) detail += " " + json.Serialize(error["errors"]);
                        }
                    }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                    if (token.Length != 0) detail = detail.Replace(token, "[已隐藏]");
                    if (detail.Length > 800) detail = detail.Substring(0, 800);
                    int status = (int)response.StatusCode;
                    throw new ApiException(status, "GitHub 返回 " + status + " " + detail);
                }
            }
        }

        private object Call(string method, string path, object body = null)
        {
            using (var response = Request(method, path, body, "application/vnd.github+json"))
                return json.DeserializeObject(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }

        private Map Get(string path) { return (Map)Call("GET", path); }
        private static Map Obj(Map value, string key) { return (Map)value[key]; }
        private static IEnumerable<Map> Items(object value) { return ((object[])value).Cast<Map>(); }

        private static string Text(Map value, string key)
        {
            object item;
            return value.TryGetValue(key, out item) && item != null ? Convert.ToString(item) : "";
        }

        private static string EscapePath(string path)
        {
            return string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
        }

        public string DefaultBranch()
        {
            return Text(Get(repository), "default_branch");
        }

        public string Create(string owner, string name, string description, bool isPrivate)
        {
            guard.Text(description, "仓库简介");
            if (!Text(Get("/user"), "login").Equals(owner, StringComparison.OrdinalIgnoreCase))
                throw new IOException("创建个人仓库时，所有者须与令牌所属的 GitHub 用户一致。");
            var created = (Map)Call("POST", "/user/repos",
                new { name = name, description = description, @private = isPrivate, auto_init = true });
            return Text(created, "default_branch");
        }

        private string Head(string branch)
        {
            return Text(Obj(Get(repository + "/git/ref/heads/" + EscapePath(branch)), "object"), "sha");
        }

        public Snapshot ReadBranch(string branch)
        {
            string head;
            try { head = Head(branch); }
            catch (ApiException ex)
            {
                if (ex.Status == 409) return new Snapshot {
                    Files = new Dictionary<string, FileEntry>(StringComparer.Ordinal)
                };
                throw;
            }
            return ReadCommit(head);
        }

        private Snapshot ReadCommit(string sha)
        {
            string tree = Text(Obj(Get(repository + "/git/commits/" + sha), "tree"), "sha");
            return new Snapshot { Head = sha, Tree = tree, Files = ReadTree(tree) };
        }

        private Dictionary<string, FileEntry> ReadTree(string sha)
        {
            string endpoint = repository + "/git/trees/";
            Map flat = Get(endpoint + sha + "?recursive=1");
            var files = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
            if (!Convert.ToBoolean(flat["truncated"]))
            {
                AddTree(files, flat, "", null);
                return files;
            }
            var pending = new Stack<FileEntry>();
            pending.Push(new FileEntry { Sha = sha, Path = "" });
            while (pending.Count != 0)
            {
                FileEntry folder = pending.Pop();
                Map tree = Get(endpoint + folder.Sha);
                if (Convert.ToBoolean(tree["truncated"]))
                    throw new IOException("GitHub 返回的目录列表不完整，已停止操作。");
                AddTree(files, tree, folder.Path, pending);
            }
            return files;
        }

        private static void AddTree(Dictionary<string, FileEntry> files, Map tree, string prefix, Stack<FileEntry> pending)
        {
            foreach (Map item in Items(tree["tree"]))
            {
                var entry = new FileEntry {
                    Path = LocalFiles.Join(prefix, Text(item, "path")), Sha = Text(item, "sha"),
                    Type = Text(item, "type"), Mode = Text(item, "mode"),
                    Size = item.ContainsKey("size") ? Convert.ToInt64(item["size"]) : 0
                };
                files.Add(entry.Path, entry);
                if (entry.Type == "tree" && pending != null) pending.Push(entry);
            }
        }

        public static string BlobSha(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false)) return BlobSha(stream);
        }

        public static string BlobSha(Stream stream, CancellationToken cancellation = default(CancellationToken), byte[] buffer = null)
        {
            string length = (stream.Length - stream.Position).ToString(CultureInfo.InvariantCulture);
            byte[] header = Encoding.ASCII.GetBytes("blob " + length + "\0");
            using (var sha = SHA1.Create())
            using (var data = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
            {
                data.Write(header, 0, header.Length);
                if (buffer == null) stream.CopyTo(data);
                else
                {
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        data.Write(buffer, 0, read);
                    }
                }
                data.FlushFinalBlock();
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        public void Download(FileEntry file, Stream output)
        {
            using (var response = Request("GET", repository + "/git/blobs/" + file.Sha, null, "application/vnd.github.raw+json"))
            using (var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
            using (var sha = SHA1.Create())
            {
                byte[] header = Encoding.ASCII.GetBytes("blob " + file.Size + "\0");
                sha.TransformBlock(header, 0, header.Length, header, 0);
                byte[] buffer = new byte[65536];
                long total = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > file.Size) throw new IOException("GitHub 返回的文件大小与清单不符。");
                    sha.TransformBlock(buffer, 0, read, buffer, 0);
                    output.Write(buffer, 0, read);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                string actual = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                if (total != file.Size || actual != file.Sha)
                    throw new IOException("下载内容未通过 Git 对象校验：" + file.Path);
            }
        }

        private static Map Change(string path, string sha, string mode)
        {
            return new Map { { "path", path }, { "mode", mode }, { "type", "blob" }, { "sha", sha } };
        }

        public Snapshot PrepareUpload(string branch, string defaultBranch, bool newBranch)
        {
            if (!newBranch) return ReadBranch(branch);
            try { Head(branch); }
            catch (ApiException ex)
            {
                if (ex.Status == 404) return ReadBranch(defaultBranch);
                throw;
            }
            throw new IOException("目标分支已存在。若要更新它，请取消勾选新建分支。");
        }

        public void Upload(LocalFiles local, IList<FileEntry> selected, string prefix, string branch,
            string defaultBranch, Snapshot snapshot, bool newBranch, bool onlyNew, string message, Action<string> report)
        {
            guard.Text(message, "提交说明");
            guard.Text(branch, "分支名");
            var changes = new List<Map>();
            var paths = new HashSet<string>(snapshot.Files.Keys, StringComparer.OrdinalIgnoreCase);
            var candidates = new List<FileEntry>();
            foreach (FileEntry file in selected)
            {
                string path = LocalFiles.Join(prefix, file.Path);
                guard.Text(path, "文件或目录名称");
                string diskPath = local.Resolve(file.Path);
                if (new FileInfo(diskPath).Length > FileLimit)
                    throw new IOException("单文件超过工具的 100 MiB 限制：" + file.Path);
                FileEntry existing;
                snapshot.Files.TryGetValue(path, out existing);
                if (existing != null && onlyNew)
                {
                    report("已跳过已有路径 " + path);
                    continue;
                }
                if ((existing != null && !existing.Regular) || (existing == null && paths.Contains(path)))
                    throw new IOException("目标存在目录、特殊文件或大小写冲突：" + path);
                for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                {
                    string parent = path.Substring(0, slash);
                    FileEntry parentEntry;
                    if (paths.Contains(parent) &&
                        (!snapshot.Files.TryGetValue(parent, out parentEntry) || parentEntry.Type != "tree"))
                        throw new IOException("目标父目录与远程路径冲突：" + parent);
                }
                candidates.Add(file);
            }

            if (snapshot.Head == null)
            {
                if (branch != defaultBranch || newBranch)
                    throw new IOException("空仓库请先上传到默认分支 " + defaultBranch + "。");
                if (candidates.Count == 0) return;
                FileEntry first = candidates[0];
                string path = LocalFiles.Join(prefix, first.Path);
                byte[] bytes = ReadLocal(local, first);
                Call("PUT", repository + "/contents/" + EscapePath(path),
                    new { message = message, content = Convert.ToBase64String(bytes) });
                report("已用首个文件初始化空仓库 " + path);
                candidates.RemoveAt(0);
                if (candidates.Count == 0) return;
                snapshot = ReadBranch(branch);
            }

            foreach (FileEntry file in candidates)
            {
                string path = LocalFiles.Join(prefix, file.Path);
                byte[] bytes = ReadLocal(local, file);
                string sha = BlobSha(bytes);
                FileEntry existing;
                snapshot.Files.TryGetValue(path, out existing);
                if (existing != null && (existing.Sha == sha || onlyNew)) continue;
                var blob = (Map)Call("POST", repository + "/git/blobs",
                    new { content = Convert.ToBase64String(bytes), encoding = "base64" });
                if (Text(blob, "sha") != sha) throw new IOException("GitHub 返回的对象校验不一致：" + path);
                changes.Add(Change(path, sha, existing == null ? "100644" : existing.Mode));
                report("已准备 " + path);
            }
            if (changes.Count == 0 && !newBranch)
            {
                report("没有需要提交的变化。");
                return;
            }
            string commit = changes.Count == 0 ? snapshot.Head : Commit(snapshot.Head, snapshot.Tree, changes, message);
            if (newBranch)
                Call("POST", repository + "/git/refs", new { @ref = "refs/heads/" + branch, sha = commit });
            else UpdateBranch(branch, snapshot.Head, commit);
            report("已推送至 " + branch + "，提交 " + commit.Substring(0, 8) + "，变更 " + changes.Count + " 个文件。");
        }

        public void CheckUpload(LocalFiles local, IEnumerable<FileEntry> files, string prefix, string branch, string message)
        {
            guard.Text(prefix, "目标目录");
            guard.Text(branch, "分支名");
            guard.Text(message, "提交说明");
            foreach (FileEntry file in files)
            {
                guard.Text(file.Path, "文件或目录名称");
                ReadLocal(local, file);
            }
        }

        private byte[] ReadLocal(LocalFiles local, FileEntry file)
        {
            using (var input = new FileStream(local.Resolve(file.Path), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > FileLimit) throw new IOException("单文件超过 100 MiB：" + file.Path);
                var bytes = new byte[(int)input.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = input.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0) throw new IOException("读取期间文件发生变化：" + file.Path);
                    offset += read;
                }
                try { guard.FileContent(bytes); }
                catch (IOException) { throw new IOException("已阻止上传「" + file.Path + "」。文件含有令牌或工具的本机数据。"); }
                return bytes;
            }
        }

        private string Commit(string head, string tree, List<Map> changes, string message)
        {
            var nextTree = (Map)Call("POST", repository + "/git/trees", new { base_tree = tree, tree = changes });
            var commit = (Map)Call("POST", repository + "/git/commits",
                new { message = message, tree = Text(nextTree, "sha"), parents = new[] { head } });
            return Text(commit, "sha");
        }

        private void UpdateBranch(string branch, string expectedHead, string commit)
        {
            if (Head(branch) != expectedHead) throw new IOException("远程分支已变化，请刷新后重试。");
            Call("PATCH", repository + "/git/refs/heads/" + EscapePath(branch), new { sha = commit, force = false });
        }

        public List<CommitEntry> History(string branch)
        {
            try
            {
                return Items(Call("GET", repository + "/commits?per_page=30&sha=" + Uri.EscapeDataString(branch)))
                    .Select(value => new CommitEntry {
                        Sha = Text(value, "sha"), Message = Text(Obj(value, "commit"), "message"),
                        Date = Text(Obj(Obj(value, "commit"), "committer"), "date")
                    }).ToList();
            }
            catch (ApiException ex)
            {
                if (ex.Status == 409) return new List<CommitEntry>();
                throw;
            }
        }

        public RevertPlan PlanRevert(string branch, string sha)
        {
            Map commit = Get(repository + "/git/commits/" + sha);
            Map[] parents = Items(commit["parents"]).ToArray();
            if (parents.Length > 1) throw new IOException("所选提交是合并提交，回退时需要指定主线。");
            Snapshot current = ReadBranch(branch);
            if (current.Head == null) throw new IOException("该分支没有提交可回退。");
            Snapshot after = ReadCommit(sha);
            var before = parents.Length == 0 ? new Dictionary<string, FileEntry>(StringComparer.Ordinal)
                : ReadCommit(Text(parents[0], "sha")).Files;
            var plan = new RevertPlan { Head = current.Head, Tree = current.Tree };
            foreach (string path in before.Keys.Union(after.Files.Keys, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal))
            {
                FileEntry previous, changed, present;
                before.TryGetValue(path, out previous);
                after.Files.TryGetValue(path, out changed);
                current.Files.TryGetValue(path, out present);
                if ((previous == null || previous.Type == "tree") && (changed == null || changed.Type == "tree"))
                    continue;
                if (Same(previous, changed) || Same(previous, present)) continue;
                if (new[] { previous, changed, present }.Any(file => file != null && !file.Regular) ||
                    !Same(changed, present))
                    throw new IOException("回退与当前分支存在冲突或涉及特殊文件：" + path);
                if (previous != null)
                {
                    for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                    {
                        FileEntry parent;
                        string prefix = path.Substring(0, slash);
                        if (current.Files.TryGetValue(prefix, out parent) && parent.Type != "tree")
                            throw new IOException("回退路径与当前分支中的文件冲突：" + prefix);
                    }
                }
                plan.Paths.Add(path);
                plan.Changes.Add(Change(path, previous == null ? null : previous.Sha,
                    previous == null ? changed.Mode : previous.Mode));
            }
            return plan;
        }

        private static bool Same(FileEntry left, FileEntry right)
        {
            return left == null || right == null ? left == right : left.Sha == right.Sha && left.Mode == right.Mode;
        }

        public string Revert(string branch, RevertPlan plan, string message)
        {
            guard.Text(message, "回退说明");
            if (Head(branch) != plan.Head) throw new IOException("远程分支已变化，请重新预览回退。");
            string commit = Commit(plan.Head, plan.Tree, plan.Changes, message);
            UpdateBranch(branch, plan.Head, commit);
            return commit;
        }
    }
}
