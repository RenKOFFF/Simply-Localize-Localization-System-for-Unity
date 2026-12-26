using System;
using System.IO;
using System.Linq;
using SimplyLocalize;
using SimplyLocalize.Components;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
#if TEST_ADDRESSABLES
using SimplyLocalize.Integrations.Editor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
#endif

// Run only in a disposable project. The same scene and assertions exercise both distributions.
public static class ChapterAudioBuild
{
    public static void Run()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en");
        var common = config.Sets[0];
        common.AddEntry("Diary/Subtitle");
        foreach (var language in new[] { "en", "ru" })
        {
            string address = common.Sources.Single(s => s.Language == language).Sources.Single().Address;
            string json = "Assets/SimplyLocalize/Resources/" + address + ".json";
            File.WriteAllText(json, "{\"translations\":{\"Diary/Subtitle\":\"" + (language == "en" ? "Hello" : "Привет") + "\"}}");
            AssetDatabase.ImportAsset(json);
        }
        var voice = config.AddChannel("Voice", new[] { "en" });
        voice.Mode = LocalizationChannelMode.Independent;
        var chapter = config.AddSet("Chapter one");
        voice.IncludeSet(chapter.Id);
        var line = chapter.AddEntry("Diary/Voice", LocalizationEntryKind.Asset);
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssetIfDirty(config);
        var view = new ProjectSettingsView(config);
        var create = view.Q<Button>("createAddressableTable_" + chapter.Id);
#if TEST_ADDRESSABLES
        Require(create != null, "Addressables action missing from Settings");
        string path = "Assets/ChapterVoice.asset";
        AddressableTableAuthoring.CreateTable(config, chapter.Id, "en", path);
        var source = config.Sets.Single(s => s.Id == chapter.Id).Sources.Single().Sources.Single();
        var table = AssetDatabase.LoadAssetAtPath<LocalizationAssetTable>(path);
        Require(AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(source.Address).AssetPath == path, "Wrong catalog GUID");
        bool duplicate = false;
        try { AddressableTableAuthoring.ConnectTable(config, chapter.Id, "en", table); }
        catch (InvalidOperationException) { duplicate = true; }
        Require(duplicate, "Repeated connection must keep the original table");
        bool refused = false;
        try { AddressableTableAuthoring.CreateTable(config, chapter.Id, "en", path); }
        catch (IOException) { refused = true; }
        Require(refused, "Creating a table must preserve existing files");
#else
        Require(create == null, "Unexpected Addressables action");
        Require(!UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Any(p => p.name == "com.unity.addressables"), "Unexpected dependency");
        LocalizationProjectAuthoring.CreateAssetTable(config, chapter.Id, "en");
#endif
        var importer = (AudioImporter)AssetImporter.GetAtPath("Assets/Narration.wav");
        var audioSettings = importer.defaultSampleSettings;
        audioSettings.preloadAudioData = false;
        importer.defaultSampleSettings = audioSettings;
        importer.SaveAndReimport();
        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Narration.wav");
        Require(clip != null, "Missing imported audio fixture");
        using (var edit = new LocalizationProjectAssetEdit(config))
        {
            edit.SetAsset(line.Id, "en", clip);
            edit.Commit();
        }
        var data = EditorProjectAssetData.Load(config, voice.Id, chapter.Id, LocalizationEditorReaders.Assets);
        Require(data.TryGetDirect(line.Id, "en", out var cell) && cell.Asset == clip, "Window table reader returned wrong clip");
        var driver = new GameObject("Probe").AddComponent<ChapterAudioProbe>();
#if TEST_ADDRESSABLES
        driver.tableGuid = source.Address;
        var textSet = config.AddSet("Battle");
        config.MainChannel.IncludeSet(textSet.Id);
        var battleLine = textSet.AddEntry("Wave");
        var fallback = textSet.AddEntry("OnlyEnglish");
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssetIfDirty(config);
        using (var edit = new LocalizationProjectEdit(config, textSet.Id))
        {
            foreach (var language in new[] { "en", "ru" })
            {
                edit.CreateTextSource(textSet.Id, language, "Assets/Resources/Chapter/" + language + "/Battle.json");
                edit.SetTranslation(battleLine.Id, language, language == "en" ? "Wave {0}" : "Волна {0}");
            }
            edit.SetTranslation(fallback.Id, "en", "Fallback");
            edit.Commit();
        }
        driver.textSet = textSet.Id;
        LocalizationProjectAuthoring.CreateAppearance(config, "ru");
        string csv = ProjectCsv.Export(config, includeSources: true);
        var plan = new LocalMigration(config);
        Require(plan.Changes && plan.Conflicts.Count == 0, string.Join("\n", plan.Conflicts));
        plan.Apply();
        Require(!new LocalMigration(config).Changes, "Second migration must not duplicate data");
        Require(EditorProjectTextData.Load(config).Entries.Count == 1, "Migrated JSON is not readable");
        Require(ProjectCsv.Export(config, includeSources: true) == csv, "CSV routing or entry identity changed");
        Require(!File.Exists("Assets/Resources/Chapter/en/Battle.json"), "Duplicate Resources copy");
        using (var edit = new LocalizationProjectEdit(config, common.Id, textSet.Id))
        {
            edit.MoveTextEntry(battleLine.Id, common.Id);
            edit.Commit();
        }
        using (var edit = new LocalizationProjectEdit(config, common.Id, textSet.Id))
        {
            edit.MoveTextEntry(battleLine.Id, textSet.Id);
            edit.Commit();
        }
        Require(ProjectCsv.Export(config, includeSources: true) == csv, "Round-trip between Addressables tables lost data");
        using (var edit = new LocalizationProjectEdit(config, common.Id))
        {
            edit.SetTranslation(common.Entries.Single().Id, "ru", "Привет");
            edit.Commit();
        }
        Debug.Log("PASS: migrated local texts and appearance");
#endif
        driver.channel = voice.Id;
        driver.set = chapter.Id;
        driver.first = new GameObject("Chapter");
        driver.second = new GameObject("Overlapping chapter owner");
        driver.first.SetActive(false);
        driver.second.SetActive(false);
        ProjectSettingsView.BindChapter(driver.second, voice.Id, chapter.Id);
        var sound = driver.first.AddComponent<AudioSource>();
        sound.playOnAwake = false;
        var binding = driver.first.AddComponent<LocalizedAudioClip>();
        binding.ChannelId = voice.Id;
        binding.SetId = chapter.Id;
        binding.Key = line.Key;
        driver.source = sound;
        Require(EditorSceneManager.SaveScene(scene, "Assets/Chapter.unity"), "Save scene failed");
#if TEST_ADDRESSABLES
        AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult content);
        Require(string.IsNullOrEmpty(content.Error), "Addressables build failed: " + content.Error);
        AddressableAssetSettingsDefaultObject.Settings.BuildAddressablesWithPlayerBuild =
            AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
#endif
        bool web = EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL;
        if (web) PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Chapter.unity" }, web ? "Build/Web" : "Build/Chapter.exe",
            web ? BuildTarget.WebGL : BuildTarget.StandaloneWindows64, BuildOptions.None);
        Require(report.summary.result == BuildResult.Succeeded, "Player build failed");
    }

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
