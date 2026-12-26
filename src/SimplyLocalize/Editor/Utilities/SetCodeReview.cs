using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEditor.Compilation;

namespace SimplyLocalize.Editor.Utilities
{
    internal sealed class SetCodeReview
    {
        internal sealed class Replacement
        {
#pragma warning disable CS0649
            public string file, key, before, after;
            public int line, start;
#pragma warning restore CS0649
            [JsonIgnore] public bool selected;
        }

        internal readonly List<Replacement> Suggestions = new();
        internal readonly List<LocalizationCodeScan.Hit> Manual = new();
        internal readonly Dictionary<string, byte[]> Files = new();
        internal string Notice;
        private readonly BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
        private readonly ProjectCodeAnalysis compiler = new();
        private readonly ProjectCodeAnalysis.Group[] assemblies;
        private readonly LocalizationCodeScan.Catalog catalog;
        private readonly string[] methods;
        private readonly HashSet<string> keys;
        private readonly string destination;

        // Only capture Unity state here. The worker receives ordinary managed values.
        internal SetCodeReview(LocalizationProjectConfig config, string from, string to, HashSet<string> keys,
            ProjectCodeAnalysis.Group[] groups = null)
        {
            if (from != config.MainChannel.DefaultSetId)
            {
                Notice = "Review explicit set references and custom lookup methods manually. Automatic fixes cover Main default lookups only.";
            }
            assemblies = groups ?? ProjectCodeAnalysis.Groups(AssembliesType.PlayerWithoutTestAssemblies);
            methods = LocalizationCodeSearchSettings.Parse(LocalizationCodeSearchSettings.instance.Methods);
            catalog = new LocalizationCodeScan.Catalog(config);
            this.keys = keys;
            destination = to;
        }

        internal void Scan(CancellationToken token, IProgress<string> progress)
        {
            token.ThrowIfCancellationRequested();
            var files = assemblies.SelectMany(a => a.files).Distinct().ToArray();
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (Files.Count % 100 == 0) progress?.Report($"Reading game scripts… {Files.Count} / {files.Length}");
                byte[] original = File.ReadAllBytes(file);
                Files.Add(file, original);
                sources.Add(file, EditorTextEncoding.Decode(original, file, out _, out _));
            }
            progress?.Report($"Checking calls in {files.Length} game scripts…");
            var report = LocalizationCodeScan.Run(files, catalog, methods, token, keys, sources);
            if (Notice == null && Files.Count > 0)
            {
                try
                {
                    progress?.Report("Confirming C# symbols with Roslyn…");
                    token.ThrowIfCancellationRequested();
                    Suggestions.AddRange(compiler.Analyze<Replacement>(JsonConvert.SerializeObject(new { assemblies, sources, keys, destination }), token));
                    foreach (var group in Suggestions.GroupBy(s => s.file))
                    {
                        token.ThrowIfCancellationRequested();
                        string text = sources[group.Key];
                        foreach (var item in group)
                            if (!keys.Contains(item.key) || text.Substring(item.start, item.before.Length) != item.before)
                                throw new IOException("Scripts changed during analysis. Refresh the preview.");
                    }
                }
                catch (Exception e) when (!token.IsCancellationRequested)
                { Suggestions.Clear(); Notice = "Manual review required. " + e.Message; }
            }
            // Account for occurrences separately, even when two calls share the same line.
            var covered = Suggestions.GroupBy(s => (s.file, s.line, s.key)).ToDictionary(g => g.Key, g => g.Count());
            var literals = report.Literals.ToLookup(h => (h.File, h.Line, h.Key));
            var used = new HashSet<LocalizationCodeScan.Hit>();
            foreach (var hit in report.Hits)
            {
                token.ThrowIfCancellationRequested();
                if (hit.State != LocalizationCodeScan.Status.Dynamic && hit.State != LocalizationCodeScan.Status.ReadError && !keys.Contains(hit.Key)) continue;
                var location = (hit.File, hit.Line, hit.Key);
                var literal = literals[location].FirstOrDefault(h => !used.Contains(h));
                if (literal != null) used.Add(literal);
                if (covered.TryGetValue(location, out var count) && count > 0 &&
                    (hit.Method.EndsWith(".Get", StringComparison.Ordinal) || hit.Method.EndsWith(".HasKey", StringComparison.Ordinal)))
                    covered[location]--;
                else Manual.Add(hit);
            }
            // Include possible project wrappers even when they are absent from C# Usages settings.
            Manual.AddRange(report.Literals.Where(h => !used.Contains(h)));
        }

        internal void ValidateContext()
        {
            var current = ProjectCodeAnalysis.Groups(AssembliesType.PlayerWithoutTestAssemblies);
            if (target != EditorUserBuildSettings.activeBuildTarget ||
                !methods.SequenceEqual(LocalizationCodeSearchSettings.Parse(LocalizationCodeSearchSettings.instance.Methods)) ||
                current.Length != assemblies.Length || current.Where((group, i) =>
                    !group.files.SequenceEqual(assemblies[i].files) || !group.defines.SequenceEqual(assemblies[i].defines) ||
                    !group.references.SequenceEqual(assemblies[i].references)).Any())
                throw new InvalidOperationException("Scripts, platform, compiler settings or search methods changed. Rescan before applying.");
        }

        internal void ValidateFiles(CancellationToken token)
        {
            foreach (var pair in Files)
            {
                token.ThrowIfCancellationRequested();
                if (!EditorFileTransaction.Equal(pair.Value, EditorFileTransaction.Read(pair.Key)))
                    throw new IOException("Script changed since preview. Rescan: " + pair.Key);
            }
        }

        internal void Stage(LocalizationProjectEdit edit)
        {
            foreach (var group in Suggestions.Where(r => r.selected).GroupBy(r => r.file))
            {
                byte[] original = Files[group.Key];
                string text = EditorTextEncoding.Decode(original, group.Key, out var encoding, out var bom);
                int bound = text.Length;
                foreach (var r in group.OrderByDescending(r => r.start))
                {
                    if (r.start + r.before.Length > bound || text.Substring(r.start, r.before.Length) != r.before)
                        throw new InvalidOperationException("Overlapping or stale replacements. Review " + group.Key);
                    text = text.Remove(r.start, r.before.Length).Insert(r.start, r.after);
                    bound = r.start;
                }
                var bytes = encoding.GetBytes(text);
                edit.ScriptChanges.Add(new LocalizationProjectChange.FileChange(group.Key, original, bom ? encoding.GetPreamble().Concat(bytes).ToArray() : bytes));
            }
        }
    }
}
