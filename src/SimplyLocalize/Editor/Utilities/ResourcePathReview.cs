using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.Compilation;

namespace SimplyLocalize.Editor.Utilities
{
    internal sealed class ResourcePathReview
    {
        internal sealed class Hit
        {
#pragma warning disable CS0649
            public string File, Method, Pattern, Code, Kind;
            public int Line, Column;
            public bool Exact;
#pragma warning restore CS0649
            public string[] Paths;
            public bool Confirmed, Unknown;
        }

        private readonly ProjectCodeAnalysis compiler = new();
        private readonly BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
        private readonly ProjectCodeAnalysis.Group[] assemblies;
        private readonly string[] files;
        private readonly Dictionary<string, string> sources = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> assets;
        internal IReadOnlyList<Hit> Hits { get; private set; } = Array.Empty<Hit>();
        internal string Notice { get; private set; }

        internal ResourcePathReview(IEnumerable<string> moving) : this(moving, Scripts(),
            ProjectCodeAnalysis.Groups(AssembliesType.Editor)
                .Concat(ProjectCodeAnalysis.Groups(AssembliesType.PlayerWithoutTestAssemblies)).ToArray()) { }

        internal ResourcePathReview(IEnumerable<string> moving, string[] files, ProjectCodeAnalysis.Group[] assemblies)
        {
            assets = moving.ToDictionary(p => p, ResourcesEditorTextReader.ResourceAddress);
            this.files = files;
            var project = new HashSet<string>(files, StringComparer.Ordinal);
            var included = assemblies.Select(a => new ProjectCodeAnalysis.Group
            {
                files = a.files.Where(project.Contains).ToArray(), references = a.references, defines = a.defines
            }).Where(a => a.files.Length > 0).ToList();
            var extra = files.Except(included.SelectMany(a => a.files)).ToArray();
            // Scripts outside the current compilation can still contain useful path literals.
            if (extra.Length > 0) included.Add(new ProjectCodeAnalysis.Group
                { files = extra, references = Array.Empty<string>(), defines = Array.Empty<string>() });
            this.assemblies = included.ToArray();
        }

        private static string[] Scripts() => AssetDatabase.GetAllAssetPaths()
            .Where(p => p.StartsWith("Assets/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();

        // Run against a single immutable snapshot. Unity APIs are only used during capture and validation.
        internal void Scan()
        {
            if (assets.Count == 0 || files.Length == 0) return;
            foreach (var file in files) sources.Add(file, File.ReadAllText(file));
            Hit[] candidates;
            try
            {
                candidates = compiler.Analyze<Hit>(JsonConvert.SerializeObject(new { assemblies, sources }));
            }
            catch (Exception error)
            {
                Notice = "Compiler analysis unavailable. Only literal paths were checked. Review constructed paths manually. " + error.Message;
                candidates = sources.SelectMany(s => LocalizationCodeScan.StringLiterals(s.Value)
                    .Select(l => new Hit { File = s.Key, Line = l.line, Kind = "hint", Pattern = l.value, Method = "Literal" })).ToArray();
            }
            Hits = candidates.Where(Match).GroupBy(h => (h.File, h.Line, h.Column, h.Method, h.Code, h.Pattern))
                .Select(g => g.OrderByDescending(h => h.Confirmed).First())
                .OrderBy(h => h.File, StringComparer.Ordinal).ThenBy(h => h.Line).ThenBy(h => h.Column).ToArray();
        }

        internal void Validate()
        {
            if (target != EditorUserBuildSettings.activeBuildTarget || !files.SequenceEqual(Scripts()))
                throw new InvalidOperationException("Script list or target changed. Refresh the preview.");
            foreach (var source in sources)
                if (File.ReadAllText(source.Key) != source.Value)
                    throw new IOException("Script changed since preview. Check " + source.Key);
        }

        private bool Match(Hit hit)
        {
            string pattern = hit.Pattern.Replace('\\', '/');
            bool folder = hit.Kind == "folder";
            if (folder) pattern = pattern.TrimEnd('/');
            hit.Pattern = pattern.Replace('\0', '*');
            if (pattern.Length > 0 && pattern.All(c => c == '\0' || c == '/'))
            {
                hit.Unknown = folder || hit.Kind == "resource";
                hit.Paths = Array.Empty<string>();
                return hit.Unknown;
            }
            hit.Paths = assets.Where(pair => hit.Kind switch
                {
                    "resource" => Matches(pattern, pair.Value),
                    "folder" => FolderMatches(pattern, pair.Value),
                    "asset" => Matches(pattern, pair.Key),
                    _ => Matches(pattern, pair.Key) || Matches(pattern, pair.Value) ||
                         Matches(pattern, pair.Key.Substring(pair.Key.LastIndexOf("/Resources/", StringComparison.Ordinal) + 1))
                })
                .Select(pair => pair.Key).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            hit.Confirmed = hit.Kind != "hint" && hit.Exact && !pattern.Contains('\0');
            return hit.Paths.Length > 0;
        }

        private static bool FolderMatches(string pattern, string address)
        {
            if (pattern.Length == 0 || Matches(pattern, address)) return true;
            for (int i = address.IndexOf('/'); i >= 0; i = address.IndexOf('/', i + 1))
                if (Matches(pattern, address.Substring(0, i))) return true;
            return false;
        }

        // Match the complete path, allowing only unresolved expressions to consume arbitrary text.
        private static bool Matches(string pattern, string value)
        {
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (!pattern.Contains('\0')) return string.Equals(value, pattern, comparison);
            var parts = pattern.Split('\0');
            if (!value.StartsWith(parts[0], comparison) || !value.EndsWith(parts[^1], comparison)) return false;
            int pos = parts[0].Length;
            for (int i = 1; i < parts.Length - 1; i++)
            {
                int next = value.IndexOf(parts[i], pos, comparison);
                if (next < 0) return false;
                pos = next + parts[i].Length;
            }
            return pos <= value.Length - parts[^1].Length;
        }
    }
}
