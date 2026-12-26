using System;
using System.IO;
using System.Linq;
using SimplyLocalize.Data;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace SimplyLocalize.Editor
{
    // Generate only the startup project's linked, bundled tables. Never edit a project asset.
    internal sealed class PlayerSheetIndexBuild : BuildPlayerProcessor
    {
        internal static Func<LocalizationSourceReference, bool> IsBundledAddressable;
        public override int callbackOrder => 1000;

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            var target = context.BuildPlayerOptions.target;
            if (target == BuildTarget.Android || target == BuildTarget.WebGL) return;
            var config = AssetDatabase.LoadAssetAtPath<LocalizationProjectConfig>(LocalizationProjectAuthoring.ConfigAssetPath);
            if (config == null || config.SheetUpdates == SheetUpdateMode.Off || config.PlayerSheets == null) return;
            ResourcesEditorTextReader reader = null;
            foreach (var link in config.PlayerSheets)
            {
                try
                {
                    reader ??= new ResourcesEditorTextReader();
                    string relative = PlayerSheetSchema.IndexPath(link.CacheId);
                    if (File.Exists(Path.Combine(Application.streamingAssetsPath, relative)))
                        throw new IOException("StreamingAssets already contains " + relative);
                    var path = Path.Combine("Library", relative);
                    Write(config, link, path, source =>
                    {
                        if (source.ProviderId == LocalizationSourceReference.AddressablesProvider &&
                            IsBundledAddressable?.Invoke(source) != true)
                            throw new InvalidOperationException("Expected a local Addressables group for " + source.Address);
                        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(reader.ResolveAssetPath(source));
                        if (!asset) throw new InvalidOperationException("Missing TextAsset at " + source.Address);
                        return asset.text;
                    });
                    context.AddAdditionalPathToStreamingAssets(path, relative);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[SimplyLocalize] Skipped the worksheet index for set " + link?.Set +
                        ". The Player will validate against its tables. " + e.Message, config);
                }
            }
        }

        internal static void Write(LocalizationProjectConfig config, PlayerSheetLink link, string path,
            Func<LocalizationSourceReference, string> read)
        {
            var channel = config.Channels.Single(c => c.Id == link.Channel && c.SetIds.Contains(link.Set));
            var set = config.Sets.Single(s => s.Id == link.Set);
            var sources = link.ResolveSources(channel, set);
            var ids = set.Entries.Where(e => e.Kind == LocalizationEntryKind.Text).ToDictionary(e => e.Key, e => e.Id);
            var schema = new PlayerSheetSchema(sources.Keys);
            int size = 0, rows = 0;
            long characters = 0;
            foreach (var column in sources)
            {
                var json = read(column.Value);
                var values = LocalizationFileParser.Parse(json);
                size = Math.Max(size, json.Length);
                rows = Math.Max(rows, values.Count);
                characters = Math.Max(characters, values.Sum(p => (long)p.Key.Length + (p.Value?.Length ?? 0)));
                foreach (var pair in values)
                    if (ids.TryGetValue(pair.Key, out string id)) schema.Add(id, pair.Key, column.Key, pair.Value);
            }
            PlayerSheetDownload.SaveCache(path, schema.EncodeIndex(size, rows, characters),
                PlayerSheetSchema.Binding(link.CacheId, sources, ids));
        }
    }
}
