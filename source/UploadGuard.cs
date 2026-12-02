using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PortableGitHub
{
    internal sealed class UploadGuard
    {
        internal const string StateHeader = "GHFILES-LOCAL-STATE/1\r\n";
        private static readonly byte[] DpapiHeader = {
            1, 0, 0, 0, 0xd0, 0x8c, 0x9d, 0xdf, 0x01, 0x15, 0xd1, 0x11,
            0x8c, 0x7a, 0x00, 0xc0, 0x4f, 0xc2, 0x97, 0xeb
        };
        private static readonly string[] TokenPrefixes = { "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_" };
        private static readonly Regex TokenPattern = new Regex(
            @"(?:gh[pousr]_|github_pat_)[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant);
        private readonly string[] known;
        private readonly byte[][] knownBytes;

        public UploadGuard(IEnumerable<string> credentials)
        {
            known = credentials.Where(value => value != null && value.Length >= 8).Distinct(StringComparer.Ordinal).ToArray();
            knownBytes = known.SelectMany(value => new[] {
                Encoding.UTF8.GetBytes(value), Encoding.Unicode.GetBytes(value), Encoding.BigEndianUnicode.GetBytes(value)
            }).ToArray();
        }

        public void Text(string value, string field)
        {
            if (known.Any(value.Contains) || TokenPattern.IsMatch(value))
                throw new IOException(field + "含有 GitHub 令牌，已阻止发送。");
        }

        public void FileContent(byte[] bytes)
        {
            if (Matches(bytes, 0, DpapiHeader) || Matches(bytes, 0, Encoding.ASCII.GetBytes(StateHeader)) ||
                IsLegacyState(bytes) || knownBytes.Any(needle => Contains(bytes, needle)) ||
                TokenPrefixes.Any(prefix => HasToken(bytes, prefix)))
                throw new IOException("所选文件包含令牌或工具的本机数据，已阻止上传。");
        }

        private static bool IsLegacyState(byte[] bytes)
        {
            int start = Matches(bytes, 0, new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            while (start < bytes.Length && (bytes[start] == ' ' || bytes[start] == '\t' ||
                bytes[start] == '\r' || bytes[start] == '\n')) start++;
            if (start == bytes.Length || bytes[start] != '{') return false;
            return (Contains(bytes, Encoding.ASCII.GetBytes("\"ProfileId\":")) &&
                Contains(bytes, Encoding.ASCII.GetBytes("\"UploadPrefix\":")) &&
                Contains(bytes, Encoding.ASCII.GetBytes("\"PullPrefix\":"))) ||
                (Contains(bytes, Encoding.ASCII.GetBytes("\"RecordedUtc\":")) &&
                Contains(bytes, Encoding.ASCII.GetBytes("\"Files\":")));
        }

        private static bool HasToken(byte[] bytes, string prefix)
        {
            foreach (var encoding in new[] { Encoding.ASCII, Encoding.Unicode, Encoding.BigEndianUnicode })
            {
                byte[] pattern = encoding.GetBytes(prefix);
                int width = pattern.Length / prefix.Length;
                int offset = 0;
                while ((offset = Find(bytes, pattern, offset)) >= 0)
                {
                    int valueAt = offset + pattern.Length;
                    int count = 0;
                    while (count < 20 && valueAt <= bytes.Length - width)
                    {
                        byte letter = bytes[valueAt + (encoding == Encoding.BigEndianUnicode ? 1 : 0)];
                        if (width == 2 && bytes[valueAt + (encoding == Encoding.BigEndianUnicode ? 0 : 1)] != 0) break;
                        if (!(letter >= 'a' && letter <= 'z' || letter >= 'A' && letter <= 'Z' ||
                            letter >= '0' && letter <= '9' || letter == '_')) break;
                        count++;
                        valueAt += width;
                    }
                    if (count == 20) return true;
                    offset++;
                }
            }
            return false;
        }

        private static bool Contains(byte[] bytes, byte[] needle) { return Find(bytes, needle, 0) >= 0; }

        private static int Find(byte[] bytes, byte[] needle, int offset)
        {
            while (offset <= bytes.Length - needle.Length)
            {
                offset = Array.IndexOf(bytes, needle[0], offset);
                if (offset < 0 || offset > bytes.Length - needle.Length) break;
                if (Matches(bytes, offset, needle)) return offset;
                offset++;
            }
            return -1;
        }

        private static bool Matches(byte[] bytes, int offset, byte[] needle)
        {
            if (offset > bytes.Length - needle.Length) return false;
            for (int i = 0; i < needle.Length; i++)
                if (bytes[offset + i] != needle[i]) return false;
            return true;
        }
    }
}
