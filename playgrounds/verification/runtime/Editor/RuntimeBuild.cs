using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SimplyLocalize;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class RuntimeBuild
{
    public static void Run()
    {
        PlayerSettings.companyName = "SLRuntime-" + Guid.NewGuid().ToString("N");
        PlayerSettings.productName = "Probe";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        const string scenePath = "Assets/Probe.unity";
        if (!File.Exists(scenePath)) CreateScene(scenePath);
        Directory.CreateDirectory("Build");
        bool development = Environment.GetCommandLineArgs().Contains("-slDevelopment");
        var report = BuildPipeline.BuildPlayer(new[] { scenePath }, "Build/Probe.exe",
            BuildTarget.StandaloneWindows64, development ? BuildOptions.Development : BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Build failed");
    }

    private static void CreateScene(string path)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var codes = new[] { "en", "de" };
        var config = LocalizationProjectConfig.Create(codes);
        var common = config.Sets.Single();
        common.AddEntries(Enumerable.Range(0, 10000).Select(i => new LocalizationEntryDefinition("Line" + i, LocalizationEntryKind.Text)));
        var chapter = config.AddSet("Chapter");
        config.MainChannel.IncludeSet(chapter.Id);
        chapter.AddEntry("Voice", LocalizationEntryKind.Asset);
        chapter.AddEntry("Poster", LocalizationEntryKind.Asset);
        Directory.CreateDirectory("Assets/Resources");
        AssetDatabase.Refresh();
        foreach (var code in codes)
        {
            var translations = common.Entries.ToDictionary(e => e.Key, e => code + " " + e.Key);
            File.WriteAllText($"Assets/Resources/Text-{code}.json", JsonConvert.SerializeObject(new { translations }));
            common.SetSources(code, new LocalizationSourceReference("resources", "Text-" + code, LocalizationSourceKind.TextTable));
            var table = ScriptableObject.CreateInstance<LocalizationAssetTable>();
            var poster = new Texture2D(1024, 1024, TextureFormat.RGBA32, false);
            poster.Apply();
            AssetDatabase.CreateAsset(poster, $"Assets/Poster-{code}.asset");
            table.Set("Poster", poster);
            table.Set("Voice", SilentClip(code));
            AssetDatabase.CreateAsset(table, $"Assets/Resources/Chapter-{code}.asset");
            chapter.SetSources(code, new LocalizationSourceReference("resources", "Chapter-" + code, LocalizationSourceKind.AssetTable));
        }
        // The script loads this file from the game's pack folder, outside Resources.
        File.WriteAllText("pl.slang.json", JsonConvert.SerializeObject(new {
            schemaVersion = 1, mode = "add", projectId = config.MainChannelId, packId = "bench",
            language = "pl", fallback = "en", displayName = "Polski",
            sets = new[] { new { setId = common.Id, entries = common.Entries.Select(e => new { entryId = e.Id, value = "pl " + e.Key }) } }
        }));
        config.ValidateOrThrow();
        AssetDatabase.CreateAsset(config, "Assets/Config.asset");
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        new GameObject("Runtime probe").AddComponent<RuntimeProbe>().config = config;
        if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException("Cannot save scene");
    }

    private static AudioClip SilentClip(string code)
    {
        const int bytes = 30 * 44100 * 2;
        string path = $"Assets/Voice-{code}.wav";
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(Encoding.ASCII.GetBytes("RIFF"));
            file.Write(36 + bytes);
            file.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            file.Write(16); file.Write((short)1); file.Write((short)1);
            file.Write(44100); file.Write(88200); file.Write((short)2); file.Write((short)16);
            file.Write(Encoding.ASCII.GetBytes("data"));
            file.Write(bytes);
            file.Write(new byte[bytes]);
        }
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
    }
}
