using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M24 receipt source facts (commit SHA, clean-tree check, compile-settings and source hashes) for engine-package
    // EditMode fixtures. This is a verbatim copy of CoreMechanicsRegressionMatrixEditModeTests.SourceInfo (Demo test
    // assembly, which this assembly cannot reference); ENG-M24-001 keeps its own copy unchanged. Both copies must produce
    // what Tools/AssertM24CoreRegressionTests.source_hash_at recomputes from the expected commit, so any drift between
    // them fails closed in the assert scripts.
    /// <summary>Reads the checked-out commit from git metadata (read-only, no git process). "UNKNOWN" if absent.</summary>
    internal static class M24ReceiptSource
    {
        public static string RepositoryRoot([CallerFilePath] string thisFile = "")
        {
            foreach (var start in new[] { SafeFullDirectory(thisFile), Directory.GetCurrentDirectory() })
                for (var dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                    if (File.Exists(Path.Combine(dir, "Packages", "manifest.json")) &&
                        (Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"))))
                        return dir;
            return null;
        }

        public static string HeadSha()
        {
            try
            {
                var root = RepositoryRoot();
                if (root == null) return "UNKNOWN";
                var dotGit = Path.Combine(root, ".git");
                var gitDir = dotGit;
                if (File.Exists(dotGit))
                {
                    var line = File.ReadAllText(dotGit).Trim();
                    if (!line.StartsWith("gitdir:", StringComparison.Ordinal)) return "UNKNOWN";
                    gitDir = line.Substring(7).Trim();
                    if (!Path.IsPathRooted(gitDir)) gitDir = Path.GetFullPath(Path.Combine(root, gitDir));
                }
                var common = gitDir;
                var commonFile = Path.Combine(gitDir, "commondir");
                if (File.Exists(commonFile))
                {
                    common = File.ReadAllText(commonFile).Trim();
                    if (!Path.IsPathRooted(common)) common = Path.GetFullPath(Path.Combine(gitDir, common));
                }
                var head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
                if (!head.StartsWith("ref:", StringComparison.Ordinal)) return Hex(head);
                var name = head.Substring(4).Trim();
                foreach (var dir in new[] { gitDir, common })
                {
                    var refFile = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(refFile)) return Hex(File.ReadAllText(refFile).Trim());
                }
                var packed = Path.Combine(common, "packed-refs");
                if (File.Exists(packed))
                    foreach (var l in File.ReadAllLines(packed))
                    {
                        var parts = l.Split(' ');
                        if (parts.Length == 2 && parts[1] == name) return Hex(parts[0]);
                    }
                return "UNKNOWN";
            }
            catch (Exception) { return "UNKNOWN"; }
        }

        public sealed class TreeInfo
        {
            public string State = "UNKNOWN";
            public string Why = "UNKNOWN";
            public string UnityGenerated = "UNKNOWN";
            public string SettingsHash = "UNKNOWN";
            public string SourceHash = "UNKNOWN";
        }

        public static readonly Lazy<TreeInfo> Tree = new Lazy<TreeInfo>(ReadTree);

        /// <summary>The only tracked file Unity 6000.6.5f1 has been observed to rewrite in this project before the
        /// EditMode tests run (Unity rewrites AddressableAssetsData/* and ProjectSettings.asset later in the run, so run
        /// scripts must restore those before every run). It is excused (and listed in gen=) only as an unstaged
        /// modification; any other change is tree=dirty.</summary>
        public static readonly string[] UnityGeneratedFiles = { "ProjectSettings/ProjectAuditorSettings.asset" };

        /// <summary>ProjectSettings.asset sections that change how the C# sources compile (hashed into defs= and src=,
        /// as defence in depth: ProjectSettings.asset itself is not excused from the clean-tree check).</summary>
        public static readonly string[] CompileSettingsKeys =
        {
            "scriptingDefineSymbols", "additionalCompilerArguments", "allowUnsafeCode", "apiCompatibilityLevel",
            "apiCompatibilityLevelPerPlatform", "editorAssembliesCompatibilityLevel", "useDeterministicCompilation",
            "suppressCommonWarnings", "scriptingRuntimeVersion", "scriptingBackend", "activeInputHandler",
        };

        private static readonly string[] CodeExtensions = { ".cs", ".asmdef", ".asmref", ".rsp" };

        /// <summary>tree=clean only if `git status --porcelain` lists nothing except untracked ServerData/ and unstaged
        /// modifications of the named UnityGeneratedFiles (why=status otherwise), no git-ignored file of any kind exists
        /// under Assets/ and no git-ignored code file or precompiled .dll under Packages/ (why=ignored), and no index entry is marked
        /// skip-worktree or assume-unchanged (why=flags), since those hide edits from `git status`.
        /// src= hashes every working-tree .cs/.asmdef/.asmref/.rsp file under Assets/ and Packages/ (tracked, untracked
        /// or ignored), Packages/manifest.json and the compile settings sections of ProjectSettings.asset (CRLF
        /// normalized); defs= hashes just those settings sections. The assert script recomputes both from the expected
        /// commit, so the tested code and compile settings are proven to be that commit's.</summary>
        private static TreeInfo ReadTree()
        {
            var info = new TreeInfo();
            try
            {
                var root = RepositoryRoot();
                if (root == null) return info;
                info.SourceHash = SourceHash(root, out info.SettingsHash);
                var status = RunGit(root, "status --porcelain=v1 --untracked-files=all");
                var ignored = RunGit(root, "ls-files -z --others --ignored --exclude-standard -- Assets Packages");
                var flags = RunGit(root, "ls-files -z -v");
                if (status == null || ignored == null || flags == null) return info;
                var why = new List<string>();
                var dirty = false;
                var generated = new List<string>();
                foreach (var raw in status.Replace("\r", string.Empty).Split('\n'))
                {
                    if (raw.Length == 0) continue;
                    if (raw.Length < 4) { dirty = true; continue; }
                    var code = raw.Substring(0, 2);
                    var path = raw.Substring(3);
                    if (code == "??" && path.StartsWith("ServerData/", StringComparison.Ordinal)) continue;
                    if (code == " M" && UnityGeneratedFiles.Contains(path, StringComparer.Ordinal))
                    {
                        generated.Add(path);
                        continue;
                    }
                    dirty = true;
                }
                if (dirty) why.Add("status");
                if (ignored.Split('\0').Any(f => f.StartsWith("Assets/", StringComparison.Ordinal) || IsCode(f) ||
                        f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) why.Add("ignored");
                // `git ls-files -v`: a lowercase tag is assume-unchanged, S/s is skip-worktree.
                if (flags.Split('\0').Any(e => e.Length > 1 && (char.IsLower(e[0]) || e[0] == 'S'))) why.Add("flags");
                generated.Sort(StringComparer.Ordinal);
                info.UnityGenerated = generated.Count == 0 ? "none" : string.Join(",", generated);
                info.Why = why.Count == 0 ? "none" : string.Join(",", why);
                info.State = why.Count == 0 ? "clean" : "dirty";
            }
            catch (Exception) { info.State = "UNKNOWN"; }
            return info;
        }

        private static string RunGit(string root, string arguments)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("git", "--no-optional-locks -C \"" + root + "\" " + arguments)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            using (var process = System.Diagnostics.Process.Start(psi))
            {
                var stderr = process.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEnd();
                stderr.Wait(30000);
                return process.WaitForExit(30000) && process.ExitCode == 0 ? output : null;
            }
        }

        private static bool IsCode(string path) =>
            CodeExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase));

        public static string SourceHash(string root, out string settingsHash)
        {
            settingsHash = "UNKNOWN";
            var files = new List<string>();
            foreach (var dir in new[] { "Assets", "Packages" })
            {
                var full = Path.Combine(root, dir);
                if (!Directory.Exists(full)) return "UNKNOWN";
                files.AddRange(Directory.GetFiles(full, "*", SearchOption.AllDirectories).Where(IsCode)
                    .Select(f => f.Substring(root.Length + 1).Replace('\\', '/')));
            }
            files.Add("Packages/manifest.json");
            var entries = new List<KeyValuePair<string, byte[]>>();
            foreach (var rel in files) entries.Add(new KeyValuePair<string, byte[]>(rel, Lf(File.ReadAllBytes(Path.Combine(root, rel)))));
            var settings = Encoding.UTF8.GetString(Lf(File.ReadAllBytes(Path.Combine(root, "ProjectSettings", "ProjectSettings.asset"))));
            var settingsEntries = CompileSettingsKeys.Select(key => new KeyValuePair<string, byte[]>(
                "ProjectSettings/ProjectSettings.asset#" + key, Encoding.UTF8.GetBytes(SettingsSection(settings, key)))).ToList();
            entries.AddRange(settingsEntries);
            settingsHash = HashEntries(settingsEntries);
            return HashEntries(entries);
        }

        /// <summary>The `  key:` line of a Unity YAML asset and every following line indented deeper than it.</summary>
        public static string SettingsSection(string text, string key)
        {
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].StartsWith("  " + key + ":", StringComparison.Ordinal)) continue;
                var section = new StringBuilder(lines[i]);
                for (var j = i + 1; j < lines.Length && lines[j].Length - lines[j].TrimStart(' ').Length > 2; j++)
                    section.Append('\n').Append(lines[j]);
                return section.ToString();
            }
            return "MISSING:" + key;
        }

        private static byte[] Lf(byte[] bytes)
        {
            var normalized = new List<byte>(bytes.Length);
            for (var i = 0; i < bytes.Length; i++)
                if (!(bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n'))
                    normalized.Add(bytes[i]);
            return normalized.ToArray();
        }

        private static string HashEntries(IEnumerable<KeyValuePair<string, byte[]>> entries)
        {
            var b = new StringBuilder();
            using (var sha = SHA256.Create())
            {
                foreach (var entry in entries.OrderBy(x => x.Key, StringComparer.Ordinal))
                    b.Append(entry.Key).Append('\0')
                        .Append(string.Concat(sha.ComputeHash(entry.Value).Select(x => x.ToString("x2")))).Append('\n');
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(b.ToString())).Select(x => x.ToString("x2")));
            }
        }

        private static string Hex(string value) =>
            value.Length == 40 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) ? value : "UNKNOWN";

        private static string SafeFullDirectory(string file)
        {
            try { return string.IsNullOrEmpty(file) ? null : Path.GetDirectoryName(Path.GetFullPath(file)); }
            catch (Exception) { return null; }
        }
    }
}
