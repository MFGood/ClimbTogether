using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClimbTogether.Game.Players
{
    public enum LookKind : byte { Hand, Voice, Character }

    internal static class LookPack
    {
        public const int MaxFiles = 1500;
        public const int MaxDepth = 3;
        private const uint Magic = 0x504C5443;
        private const int Version = 1;

        private static readonly Regex Segment = new Regex(@"^[A-Za-z0-9 _.()+\-]{1,96}$", RegexOptions.CultureInvariant);

        public static long MaxBytes(LookKind kind) => kind == LookKind.Character ? 32L << 20 : 25L << 20;

        public static string Folder(LookKind kind) => kind == LookKind.Hand ? "hands" : kind == LookKind.Voice ? "voices" : "characters";

        public static bool Allowed(LookKind kind, string relative)
        {
            string ext = Path.GetExtension(relative).ToLowerInvariant();
            switch (kind)
            {
                case LookKind.Hand: return ext == ".json" || ext == ".png";
                case LookKind.Voice: return ext == ".json" || ext == ".png" || ext == ".wav";
                default: return relative.IndexOf('/') < 0;
            }
        }

        public static bool SafeRelative(string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Length > 300) return false;
            var parts = relative.Split('/');
            if (parts.Length > MaxDepth + 1) return false;
            foreach (string p in parts)
                if (p == "." || p == ".." || !Segment.IsMatch(p) || p.EndsWith(".", StringComparison.Ordinal) || p.EndsWith(" ", StringComparison.Ordinal)) return false;
            return true;
        }

        public static List<string> Files(LookKind kind, string dir, IList<string> only)
        {
            var list = new List<string>();
            string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            IEnumerable<string> found = only ?? (IEnumerable<string>)Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            foreach (string f in found)
            {
                string full = Path.GetFullPath(Path.Combine(root, f));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) continue;
                string rel = full.Substring(root.Length).Replace('\\', '/');
                if (!SafeRelative(rel) || !Allowed(kind, rel)) continue;
                list.Add(rel);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        public static byte[] Build(LookKind kind, string dir, IList<string> only, out string error)
        {
            error = null;
            var files = Files(kind, dir, only);
            if (files.Count == 0) { error = "no files"; return null; }
            if (files.Count > MaxFiles) { error = $"{files.Count} files, over {MaxFiles}"; return null; }
            long total = 0;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(files.Count);
                foreach (string rel in files)
                {
                    var bytes = File.ReadAllBytes(Path.Combine(dir, rel));
                    total += bytes.Length;
                    if (total > MaxBytes(kind)) { error = $"over {MaxBytes(kind) >> 20} MB"; return null; }
                    var name = Encoding.UTF8.GetBytes(rel);
                    w.Write((ushort)name.Length);
                    w.Write(name);
                    w.Write(bytes.Length);
                    w.Write(bytes);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static string Hash(byte[] blob)
        {
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(blob);
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static Dictionary<string, byte[]> Read(LookKind kind, byte[] blob, out string error)
        {
            error = null;
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var r = new BinaryReader(new MemoryStream(blob)))
                {
                    if (r.ReadUInt32() != Magic || r.ReadInt32() != Version) { error = "not a look pack"; return null; }
                    int count = r.ReadInt32();
                    if (count <= 0 || count > MaxFiles) { error = $"bad file count {count}"; return null; }
                    long total = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int nameLen = r.ReadUInt16();
                        string rel = Encoding.UTF8.GetString(r.ReadBytes(nameLen));
                        int len = r.ReadInt32();
                        total += len;
                        if (len < 0 || total > MaxBytes(kind) || len > r.BaseStream.Length - r.BaseStream.Position) { error = "bad file length"; return null; }
                        var bytes = r.ReadBytes(len);
                        if (!SafeRelative(rel) || !Allowed(kind, rel)) { error = "refused file " + rel; return null; }
                        if (files.ContainsKey(rel)) { error = "duplicate file " + rel; return null; }
                        files[rel] = bytes;
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing data"; return null; }
                }
            }
            catch (Exception e) { error = e.Message; return null; }
            return files;
        }

        public static void Write(string dir, Dictionary<string, byte[]> files)
        {
            string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            foreach (var f in files)
            {
                string full = Path.GetFullPath(Path.Combine(root, f.Key));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("path escapes the folder: " + f.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllBytes(full, f.Value);
            }
        }
    }
}
