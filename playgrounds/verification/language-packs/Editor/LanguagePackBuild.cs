using System;
using System.IO;
using System.Linq;
using System.Text;
using SimplyLocalize;
using SimplyLocalize.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

// Run.ps1 copies this script into a new, empty Unity project.
public static class LanguagePackBuild
{
    public static void Run()
    {
        string runId = Guid.ParseExact(Environment.GetCommandLineArgs().SkipWhile(s => s != "-slRun").Skip(1).First(), "N").ToString("N");
        PlayerSettings.companyName = "SLPack-" + runId;
        PlayerSettings.productName = "Player-" + runId;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var config = LocalizationProjectAuthoring.Create(new[] { "en" }, "en", "en", automaticStartup: false);
        config.EnableLanguagePacks = true;
        var common = config.Sets.Single();
        var greeting = common.AddEntry("OldGreeting");
        common.AddEntry("Back");
        common.AddEntry("Settings");
        var text = common.Sources.Single().Sources.Single();
        string path = "Assets/SimplyLocalize/Resources/" + text.Address + ".json";
        WriteText(path, greeting.Key);

        var voice = config.AddChannel("Voice", new[] { "en" });
        voice.Mode = LocalizationChannelMode.Independent;
        // Both channels deliberately share Common so an override leaking outside Main is visible.
        voice.IncludeSet(common.Id, true);
        common.AddEntry("Spoken", LocalizationEntryKind.Asset);
        var table = ScriptableObject.CreateInstance<LocalizationAssetTable>();
        table.Set("Spoken", CreateSilentClip());
        AssetDatabase.CreateAsset(table, "Assets/SimplyLocalize/Resources/Voice.asset");
        common.SetSources("en", text, new LocalizationSourceReference("resources", "Voice", LocalizationSourceKind.AssetTable));
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssets();

        Directory.CreateDirectory("Templates");
        File.WriteAllText("Templates/en.slang.json", LanguagePackExporter.ExportOverrides(config, "en", packId: "repair"));
        File.WriteAllText("Templates/pl.slang.json", LanguagePackExporter.ExportNewLanguage(config, "pl", "Polski", "en", packId: "polish"));
        // The exported human-readable key is now stale. Both packs must still resolve by entry ID.
        common.RenameEntry(greeting.Id, "Greeting");
        WriteText(path, greeting.Key);
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssets();

        var probe = new GameObject("Language pack probe").AddComponent<LanguagePackProbe>();
        probe.greetingId = greeting.Id;
        probe.voiceId = voice.Id;
        if (!EditorSceneManager.SaveScene(scene, "Assets/Probe.unity")) throw new IOException("Cannot save scene.");
        Directory.CreateDirectory("Build");
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Probe.unity" }, "Build/Probe.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Player build failed.");
        Debug.Log("PACK_BUILD_PASS entry=" + greeting.Id);
    }

    private static void WriteText(string path, string key)
    {
        File.WriteAllText(path, "{\"translations\":{\"" + key + "\":\"Hello {0}\",\"Back\":\"Back\",\"Settings\":\"Settings\"}}");
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
    }

    private static AudioClip CreateSilentClip()
    {
        const string path = "Assets/Line.wav";
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(Encoding.ASCII.GetBytes("RIFF"));
            file.Write(1636);
            file.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            file.Write(16); file.Write((short)1); file.Write((short)1);
            file.Write(8000); file.Write(16000); file.Write((short)2); file.Write((short)16);
            file.Write(Encoding.ASCII.GetBytes("data"));
            file.Write(1600);
            file.Write(new byte[1600]);
        }
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
        if (!clip) throw new IOException("Missing imported audio fixture.");
        return clip;
    }
}
