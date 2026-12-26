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
        private string path;

        [SetUp] public void Setup()
        {
            path = Path.GetTempFileName();
            config = LocalizationProjectConfig.Create(new[] { "en" });
            config.Sets[0].AddEntry("UI/Play");
            config.Sets[0].AddEntry("Voice", LocalizationEntryKind.Asset);
            var other = config.AddSet("Chapter");
            other.AddEntry("UI/Play");
            other.AddEntry("Chapter/Line");
        }

        [TearDown] public void Cleanup()
        {
            File.Delete(path);
            UnityEngine.Object.DestroyImmediate(config);
        }

        private LocalizationCodeScan.Report Run(string script, params string[] wrappers)
        {
            File.WriteAllText(path, script);
            return LocalizationCodeScan.Run(new[] { path }, new LocalizationCodeScan.Catalog(config),
                wrappers.Length == 0 ? new[] { "GameText.Get" } : wrappers);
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
            Assert.That(report.Missing, Is.EqualTo(2));
            Assert.That(report.Dynamic, Is.EqualTo(2));
            Assert.That(report.Hits.Where(h => h.State == LocalizationCodeScan.Status.Missing).Select(h => h.Line),
                Is.EqualTo(new[] { 3, 4 }));
            Assert.That(report.Hits.Where(h => h.State == LocalizationCodeScan.Status.Found).Select(h => h.Line),
                Is.EqualTo(new[] { 1, 2, 5 }));
            Assert.That(report.Hits.All(h => h.File == path), Is.True);
        }

        [Test] public void ScanSummaryExplainsEmptyResultsAndKeepsWarningsWhenFiltered()
        {
            var empty = new LocalizationCodeScan.Report();
            Assert.That(LocalizationCodeSearchView.Describe(empty, 0, false, false), Does.Contain("0 scripts read").And.Contain("build target"));
            string noCalls = LocalizationCodeSearchView.Describe(Run("class Example {}"), 0, false, false);
            Assert.That(noCalls, Does.Contain("No localization calls").And.Not.Contain("0 unavailable"));
            var report = Run("Localization.Get(\"Missing\"); Localization.Get(key);");
            report.Hits.Add(new LocalizationCodeScan.Hit { State = LocalizationCodeScan.Status.ReadError });
            string filtered = LocalizationCodeSearchView.Describe(report, 0, true, true);
            Assert.That(filtered, Does.Contain("No matching calls").And.Contain("1 unavailable").And.Contain("1 dynamic")
                .And.Contain("1 unreadable").And.Contain("outdated"));
        }

        [Test] public void ReportsEveryCallForTheSameKey()
        {
            var report = Run("Localization.Get(\"UI/\\u0050lay\"); GameText.Get(@\"UI/Play\");");
            Assert.That(report.Hits.Select(h => h.Method), Is.EqualTo(new[] { "Localization.Get", "GameText.Get" }));
            Assert.That(report.Hits.All(h => h.Key == "UI/Play" && h.State == LocalizationCodeScan.Status.Found), Is.True);
        }

        [Test] public void ReadsAConfiguredSecondArgumentAndSkipsLocalMethodDeclarations()
        {
            var result = Run("static void Bind(Label label, string key) {}\n" +
                "static void Bind(Label label, string key) => Sink(key);\n" +
                "Bind(Make<A, B>(one, two), \"UI/Play\");\nBind(label, key: \"Chapter/Line\");", "Bind:2");
            Assert.That(result.Hits.Select(h => (h.Key, h.Line)), Is.EqualTo(new[] { ("UI/Play", 3), ("Chapter/Line", 4) }));
        }

        [Test] public void MixedAndReorderedWrapperArgumentsUseTheKey()
        {
            var report = Run("Bind(label: title, \"UI/Play\"); Bind(key: \"Chapter/Line\", label: title);", "Bind:2");
            Assert.That(report.Hits.Select(h => h.Key), Is.EqualTo(new[] { "UI/Play", "Chapter/Line" }));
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
            Assert.That(report.Hits.Single().Key, Is.EqualTo("UI/Play"));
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

        [Test] public void RenameActionFiltersUsingTheSavedSpelling()
        {
            var field = new TextField { value = "UI/Play" };
            var details = new VisualElement();
            LocalizationCodeSearchView.AddKeyRow(details, field, config, config.Sets[0].Entries[0].Id, field.value);
            var action = details.Q<Button>("findCodeUsages");
            Assert.That(action.style.display.value, Is.EqualTo(DisplayStyle.None));
            details.Clear();
            field.value = "UI/Continue";
            LocalizationCodeSearchView.AddKeyRow(details, field, config, config.Sets[0].Entries[0].Id, "UI/Play");
            action = details.Q<Button>("findCodeUsages");
            Assert.That(action.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(action.tooltip, Does.Contain("UI/Play"));
            Assert.That(config.Sets[0].Entries[0].Key, Is.EqualTo("UI/Play"));
        }
    }
}
