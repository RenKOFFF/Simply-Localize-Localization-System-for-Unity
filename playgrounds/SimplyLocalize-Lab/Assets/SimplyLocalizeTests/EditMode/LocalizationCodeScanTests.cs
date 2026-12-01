using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor.Utilities;
using SimplyLocalize.Editor.Windows;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    public sealed class LocalizationCodeScanTests
    {
        private LocalizationProjectConfig config;
        private string path, otherSet;

        [SetUp] public void Setup()
        {
            path = Path.GetTempFileName();
            config = LocalizationProjectConfig.Create(new[] { "en" });
            config.Sets[0].AddEntry("UI/Play");
            config.Sets[0].AddEntry("Voice", LocalizationEntryKind.Asset);
            var other = config.AddSet("Chapter");
            otherSet = other.Id;
            other.AddEntry("UI/Play");
            other.AddEntry("Chapter/Line");
        }

        [TearDown] public void Cleanup()
        {
            File.Delete(path);
            UnityEngine.Object.DestroyImmediate(config);
        }

        private LocalizationCodeScan.Report Run(string script, string key = null, string set = null)
        {
            File.WriteAllText(path, script);
            return LocalizationCodeScan.Run(new[] { path }, new LocalizationCodeScan.Catalog(config),
                new[] { "GameText.Get" }, key, set, LocalizationEntryKind.Text);
        }

        [Test] public void CoverageChecksBuiltinScopeKindAndCustomMethods()
        {
            var report = Run("Localization.Get(\"UI/Play\");\r\n" +
                "global::SimplyLocalize.Localization.GetAsset<AudioClip>(@\"Voice\");\n" +
                "Localization.HasKey(\"Chapter/Line\");\n" +
                "Localization.GetAsset<Sprite>(\"UI/Play\");\n" +
                "GameText.Get(\"Chapter/Line\");\nOther.Get(\"Missing\");\n" +
                "Localization.Get(\"Quest/\" + id); Localization.Get($\"Quest/{id}\");");
            Assert.That(report.Calls, Is.EqualTo(7));
            Assert.That(report.Dynamic, Is.EqualTo(2));
            Assert.That(report.Hits.Where(h => h.State == LocalizationCodeScan.Status.Missing).Select(h => h.Line),
                Is.EqualTo(new[] { 3, 4 }));
            Assert.That(report.Hits.All(h => h.File == path), Is.True);
        }

        [Test] public void ReferencesUseSavedSpellingAndDisambiguateDefaultSet()
        {
            const string script = "Localization.Get(\"UI/\\u0050lay\"); GameText.Get(@\"UI/Play\");";
            var main = Run(script, "UI/Play", config.MainChannel.DefaultSetId);
            Assert.That(main.Hits.Count, Is.EqualTo(2));
            var other = Run(script, "UI/Play", otherSet);
            Assert.That(other.Hits.Select(h => h.Method), Is.EqualTo(new[] { "GameText.Get" }));
        }

        [Test] public void CommentsStringsAndUnrelatedReceiversAreNotCalls()
        {
            var report = Run("// Localization.Get(\"No\")\n/* GameText.Get(\"No\") */\n" +
                "var sample = @\"Localization.Get(\"\"No\"\")\";\n" +
                "var other = $\"GameText.Get( {render(\"No\")} )\";\n" +
                "Other.Localization.Get(\"No\");\n" +
                "var text = $\"Result {Localization.Get(\"Yes\")}\";\n" +
                "Localization.Get(args: Make(1, 2), key: \"Missing\");\n" +
                "Localization.Get(\"\"\"Raw\"\"\");");
            Assert.That(report.Hits.Select(h => h.Key), Is.EquivalentTo(new[] { "Yes", "Missing", "Raw" }));
            Assert.That(report.Hits.Single(h => h.Key == "Yes").Line, Is.EqualTo(6));
        }

        [Test] public void NamedWrapperArgumentsDoNotTurnLanguageCodesIntoKeys()
        {
            var report = Run("GameText.Get(language: \"ru\", key: \"UI/Play\");");
            Assert.That(report.Calls, Is.EqualTo(1));
            Assert.That(report.Dynamic, Is.Zero);
            Assert.That(report.Hits, Is.Empty);
        }

        [Test] public void ReadFailuresStayVisibleAndWrapperNamesAreValidated()
        {
            File.Delete(path);
            var result = LocalizationCodeScan.Run(new[] { path }, new LocalizationCodeScan.Catalog(config), Array.Empty<string>());
            Assert.That(result.Files, Is.Zero);
            Assert.That(result.Hits.Single().State, Is.EqualTo(LocalizationCodeScan.Status.ReadError));
            Assert.That(LocalizationCodeSearchSettings.Parse(" GameText.Get\n\nGameText.Get\r\nQuest.Line "),
                Is.EqualTo(new[] { "GameText.Get", "Quest.Line" }));
            Assert.Throws<ArgumentException>(() => LocalizationCodeSearchSettings.Parse("Get(key)"));
        }

        [Test] public void RenameOffersManualCheckWithoutChangingDraftOrScanning()
        {
            var field = new TextField { value = "UI/Play" };
            var details = new VisualElement();
            LocalizationCodeSearchWindow.AttachToKey(field, details, config, config.Sets[0].Entries[0].Id, field.value);
            var action = details.Q<Button>("findCodeUsages");
            Assert.That(action.style.display.value, Is.EqualTo(DisplayStyle.None));
            // A restored draft must expose the same action before any keyboard event.
            field.value = "UI/Continue";
            details.Clear();
            LocalizationCodeSearchWindow.AttachToKey(field, details, config, config.Sets[0].Entries[0].Id, "UI/Play");
            action = details.Q<Button>("findCodeUsages");
            Assert.That(action.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(action.tooltip, Does.Contain("UI/Play"));
            Assert.That(config.Sets[0].Entries[0].Key, Is.EqualTo("UI/Play"));
        }
    }
}
