using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;
using UnityEngine;
using UnityEngine.TestTools;

namespace SimplyLocalize.Tests
{
    internal sealed class LanguagePackRuntimeTests
    {
        private LocalizationProjectConfig config;
        private LocalizationContentSet common;
        private LocalizationRuntime runtime;
        private Probe provider;
        private LocalizationSourceRegistry registry;
        private string folder;

        private class Probe : ILocalizationSourceProvider
        {
            internal readonly List<string> Loads = new();
            internal int Active;
            internal LocalizationAppearance Appearance;
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token)
            {
                Loads.Add(request.Source.Address);
                var en = new Dictionary<string, string> {
                    ["Play"] = "Play", ["Back"] = "Back", ["Greeting"] = "Hi {name}",
                    ["Count"] = "{0|cat|cats}", ["Bold"] = "<b>Text</b>", ["Later"] = "Later" };
                var data = request.Source.Kind == LocalizationSourceKind.Appearance
                    ? LocalizationSourceData.FromAppearance(Appearance)
                    : LocalizationSourceData.FromText(request.Language == "en" ? en : new Dictionary<string, string> { ["Play"] = "Jouer" });
                Active++;
                return Task.FromResult(new LocalizationSourceLease(data, () => { Active--; return Task.CompletedTask; }));
            }
        }

        [SetUp]
        public void SetUp()
        {
            config = LocalizationProjectConfig.Create(new[] { "en", "fr" });
            config.EnableLanguagePacks = true;
            config.Languages[0].DisplayName = "English";
            common = config.Sets[0];
            foreach (string key in new[] { "Play", "Back", "Greeting", "Count", "Bold" }) common.AddEntry(key);
            common.AddEntry("Logo", LocalizationEntryKind.Asset);
            foreach (string code in config.MainChannel.Languages)
                common.SetSources(code, new LocalizationSourceReference("test", code, LocalizationSourceKind.TextTable));
            registry = new LocalizationSourceRegistry(false);
            provider = new Probe();
            registry.Register("test", provider);
            folder = Path.Combine(Path.GetTempPath(), "SimplyLocalizeTests-" + Guid.NewGuid().ToString("N"));
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (runtime != null) yield return Wait(runtime.ReleaseAsync());
            if (provider.Appearance) UnityEngine.Object.DestroyImmediate(provider.Appearance);
            UnityEngine.Object.DestroyImmediate(config);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Assert.AreEqual(0, provider.Active);
        }

        private static IEnumerator Wait(Task operation)
        {
            float deadline = Time.realtimeSinceStartup + 15;
            while (!operation.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(operation.IsCompleted, "Language pack operation timed out.");
            operation.GetAwaiter().GetResult();
        }

        private string Document(string language, params (string key, string value)[] rows)
        {
            bool add = language != "en" && language != "fr";
            return JsonConvert.SerializeObject(new {
                schemaVersion = 1, projectId = config.MainChannelId, packId = language + "-test",
                mode = add ? "add" : "override", language, displayName = "Polski", fallback = add ? "en" : "",
                sets = config.Sets.Select(set => new { setId = set.Id, entries = rows.Where(r => set.Entries.Any(e => e.Key == r.key))
                    .Select(r => new { entryId = set.Entries.Single(e => e.Key == r.key).Id, key = "OldKey", original = "Do not trust me", value = r.value }) })
            });
        }
        private Task Start(string language, params string[] documents)
        {
            runtime = new LocalizationRuntime(config, registry, new LocalizationRuntimeOptions { LanguagePackJson = documents });
            return runtime.InitializeAsync(language);
        }

        [UnityTest]
        public IEnumerator AdditionAndOverridesArePerLanguageAndPerChannel()
        {
            var voice = config.AddChannel("Voice", new[] { "en" });
            voice.IncludeSet(common.Id, true);
            var english = Document("en", ("Play", "Start"), ("Back", "Return"));
            var polish = Document("pl", ("Play", "Graj"), ("Back", ""), ("Count", "{0|kot|koty|kotów}"));
            var options = new LocalizationRuntimeOptions { LanguagePackJson = new[] { polish, english } };
            var init = Localization.InitializeAsync(config, "PL", registry, options);
            yield return Wait(init);
            runtime = init.Result;
            Assert.AreEqual("pl", Localization.CurrentLanguage);
            CollectionAssert.AreEqual(new[] { "en", "fr", "pl" }, Localization.AvailableLanguages);
            CollectionAssert.AreEqual(new[] { "en", "fr" }, config.MainChannel.Languages);
            CollectionAssert.AreEqual(new[] { "en" }, runtime.GetAvailableLanguages(voice.Id));
            Assert.AreEqual("Polski", runtime.GetLanguageDisplayName("pl"));
            Assert.AreEqual("English", runtime.GetLanguageDisplayName("en"));
            Assert.AreEqual("Graj", runtime.Get("Play"));
            Assert.AreEqual("kotów", runtime.Get("Count", 5));
            Assert.AreEqual("Play", runtime.Format("Play", channelId: voice.Id));
            Assert.IsTrue(runtime.GetChannel().TryGetText("Back", out var back));
            Assert.AreEqual("en-test", back.LanguagePackId);
            Assert.AreEqual("Return", back.Text);
            Assert.AreEqual("pl", back.RequestedLanguage);
            Assert.AreEqual("en", back.Language);
            EntryDiagnostics Lookup(string key) => EntryDiagnostics.Live(runtime, config.MainChannelId, common.Id,
                common.Entries.Single(e => e.Key == key));
            var missing = Lookup("Back");
            Assert.AreEqual(EntryDiagnostics.State.NoTranslation, missing.Steps[0].Status);
            Assert.AreEqual("pl-test", missing.Steps[0].Address);
            Assert.AreEqual("en-test", missing.Winner.Address);
            Assert.AreEqual(EntryDiagnostics.State.TextOnly, Lookup("Logo").Steps[0].Status);
            Assert.AreEqual("pl-test", Lookup("Play").Winner.Address);
            int before = provider.Loads.Count;
            for (int i = 0; i < 1000; i++) Assert.AreEqual("Graj", runtime.Get("Play"));
            Assert.AreEqual(before, provider.Loads.Count);
            yield return Wait(runtime.SwitchLanguageAsync("fr"));
            Assert.AreEqual("Jouer", runtime.Get("Play"));
            Assert.AreEqual("Return", runtime.Get("Back"));
            yield return Wait(runtime.SwitchLanguageAsync("en"));
            Assert.AreEqual("Start", runtime.Get("Play"));
            yield return Wait(Localization.ShutdownAsync());
        }

        [UnityTest]
        public IEnumerator LocalOverrideWinsOverOnlyItsOwnWorksheetCell()
        {
            var source = new LocalizationSourceReference("resources", "SimplyLocalizeTests/Lifecycle/Text", LocalizationSourceKind.TextTable);
            var play = common.AddEntry("menu/play");
            common.SetSources("en", source);
            config.PlayerSheets.Add(new PlayerSheetLink { Channel = config.MainChannelId, Set = common.Id,
                Url = "https://docs.google.com/spreadsheets/d/example/edit#gid=17",
                Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = source.Address } } });
            config.SheetUpdates = SheetUpdateMode.WaitAtStartup;
            string response = "EntryId,Key,en\n" + play.Id + ",menu/play,Online";
            var options = new LocalizationRuntimeOptions { LanguagePackJson = new[] { Document("en", ("menu/play", "Local")) } };
            runtime = new LocalizationRuntime(config, null, options, null, (_, __, ___) => Task.FromResult(response), folder);
            yield return Wait(runtime.InitializeAsync());
            Assert.AreEqual("Local", runtime.Get("menu/play"));
            var origin = EntryDiagnostics.Live(runtime, config.MainChannelId, common.Id, play);
            Assert.AreEqual("Language pack", origin.Winner.Provider);
            Assert.AreEqual("en-test", origin.Winner.Address);
            yield return Wait(runtime.ReleaseAsync());
            options.LanguagePackJson = Array.Empty<string>();
            runtime = new LocalizationRuntime(config, null, options, null, (_, __, ___) => Task.FromException<string>(new IOException("Offline")), folder);
            yield return Wait(runtime.InitializeAsync());
            Assert.AreEqual("Online", runtime.Get("menu/play"), "Installing a user translation must leave the official cache intact.");
            origin = EntryDiagnostics.Live(runtime, config.MainChannelId, common.Id, play);
            Assert.AreEqual("Google Sheets", origin.Winner.Provider);
            Assert.AreEqual(source.Address, origin.Winner.Address);
        }

        [UnityTest]
        public IEnumerator InvalidParametersAndMarkupKeepOriginalsAndValidRowsStillApply()
        {
            yield return Wait(Start("en", Document("en", ("Play", "<sprite=1>"), ("Bold", "<b>Ready</b>"),
                ("Count", "{1}"), ("Greeting", "Hello {first}"), ("Back", "Return"), ("Logo", "Asset?"))));
            Assert.AreEqual("Play", runtime.Get("Play"));
            Assert.AreEqual("<b>Ready</b>", runtime.Get("Bold"));
            Assert.AreEqual("Hi Annie", runtime.Get("Greeting", new Dictionary<string, object> { ["name"] = "Annie" }));
            Assert.AreEqual("cats", runtime.Get("Count", 2));
            Assert.AreEqual("Return", runtime.Get("Back"));
            Assert.IsFalse(runtime.GetChannel().TryGetText("Logo", out _));
            Assert.AreEqual(2, runtime.LanguagePackMessages.Count);
            yield return Wait(runtime.ReloadAsync());
            Assert.AreEqual(2, runtime.LanguagePackMessages.Count);
        }

        [UnityTest]
        public IEnumerator RepeatedArgumentsAndRemovedTagsUseProjectText()
        {
            string repeated = string.Concat(Enumerable.Repeat("{0}", 20000));
            yield return Wait(Start("en", Document("en", ("Count", repeated), ("Bold", "Lost tags"))));
            Assert.AreEqual("cats", runtime.Get("Count", 2));
            Assert.AreEqual("<b>Text</b>", runtime.Get("Bold"));
            Assert.IsNotEmpty(runtime.LanguagePackMessages);
        }

        [UnityTest]
        public IEnumerator UnknownLanguageAfterRemovalFallsBackOnlyAtStartup()
        {
            yield return Wait(Start("pl"));
            Assert.AreEqual("en", runtime.GetChannel().RequestedLanguage);
            Assert.Throws<ArgumentException>(() => runtime.SwitchLanguageAsync("pl"));
            Assert.IsNotEmpty(runtime.LanguagePackMessages);
        }

        [UnityTest]
        public IEnumerator DisabledIgnoresExplicitDocumentsAndRejectsInstall()
        {
            config.EnableLanguagePacks = false;
            string pack = Document("pl", ("Play", "Graj"));
            yield return Wait(Start("en", pack, "{"));
            Assert.IsEmpty(runtime.LanguagePacks);
            Assert.IsEmpty(runtime.LanguagePackMessages);
            Assert.Throws<InvalidOperationException>(() => LocalizationLanguagePacks.Install(config, pack, folder));
            Assert.IsFalse(Directory.Exists(folder));
        }

        [UnityTest]
        public IEnumerator ConflictsQuarantineBothSidesWithoutSuppressingUnrelatedLanguages()
        {
            string pl = Document("pl", ("Play", "Graj"));
            string en = Document("en", ("Play", "Start"));
            yield return Wait(Start("en", pl, pl.Replace("pl-test", "second"), en, "{",
                Document("fr", ("Back", "Retour")).Replace(config.MainChannelId, Guid.NewGuid().ToString("N"))));
            Assert.AreEqual(1, runtime.LanguagePacks.Count);
            Assert.AreEqual("Start", runtime.Get("Play"));
            Assert.IsFalse(runtime.GetAvailableLanguages().Contains("pl"));
            Assert.IsNotEmpty(runtime.LanguagePackMessages);
        }

        [UnityTest]
        public IEnumerator DuplicatePackIdCannotClaimDifferentLanguages()
        {
            yield return Wait(Start("en", Document("pl", ("Play", "Graj")),
                Document("en", ("Play", "Start")).Replace("en-test", "pl-test")));
            Assert.IsEmpty(runtime.LanguagePacks);
            Assert.AreEqual("Play", runtime.Get("Play"));
        }

        [UnityTest]
        public IEnumerator OnDemandAndAppearanceReuseTheirNormalLifetimes()
        {
            var chapter = config.AddSet("Chapter");
            config.MainChannel.IncludeSet(chapter.Id, false);
            var entry = chapter.AddEntry("Later");
            chapter.SetSources("en", new LocalizationSourceReference("test", "chapter", LocalizationSourceKind.TextTable));
            config.Languages[0].Appearance = new("test", "style", LocalizationSourceKind.Appearance);
            provider.Appearance = ScriptableObject.CreateInstance<LocalizationAppearance>();
            var docs = new[] { Document("pl", ("Later", "Potem")) };
            var reference = new LocalizationEntryReference(config.MainChannelId, entry.Id);
            runtime = new LocalizationRuntime(config, registry, new LocalizationRuntimeOptions { LanguagePackJson = docs });
            docs[0] = "{}";
            yield return Wait(runtime.InitializeAsync("pl"));
            Assert.AreSame(provider.Appearance, runtime.GetChannel().GetAppearance());
            Assert.AreEqual(1, provider.Loads.Count(x => x == "style"));
            Assert.IsFalse(provider.Loads.Contains("chapter"));
            Assert.IsFalse(runtime.TryGetText(reference, out _));
            var registration = runtime.AcquireSetAsync(config.MainChannelId, chapter.Id);
            yield return Wait(registration);
            Assert.AreEqual("Potem", runtime.Format(reference));
            yield return Wait(registration.Result.ReleaseAsync());
            Assert.IsFalse(runtime.TryGetText(reference, out _));
            Assert.AreEqual(2, provider.Active);
        }

        [UnityTest]
        public IEnumerator ExistingSourceBudgetIncludesTheFallbackTable()
        {
            common.AddEntry("Extra");
            runtime = new LocalizationRuntime(config, registry, new LocalizationRuntimeOptions {
                MaxTextEntries = 7, LanguagePackJson = new[] { Document("fr", ("Extra", "Autre"), ("Play", "Jeu")) } });
            yield return Wait(runtime.InitializeAsync("fr"));
            Assert.AreEqual("Jeu", runtime.Get("Play"));
            Assert.IsFalse(runtime.GetChannel().TryGetText("Extra", out _));
            Assert.IsNotEmpty(runtime.LanguagePackMessages);
        }

        [UnityTest]
        public IEnumerator LimitsAndInvalidInputCannotBlockStartup()
        {
            yield return Wait(Start("pl", Enumerable.Repeat(Document("pl", ("Play", "Graj")), 33).ToArray()));
            Assert.IsEmpty(runtime.LanguagePacks);
            Assert.IsTrue(runtime.LanguagePackMessages.Any(m => m.Contains("32")));
            Assert.AreEqual("Play", runtime.Get("Play"));
        }

        [UnityTest]
        public IEnumerator CancellationBeforeInitializationCanRetry()
        {
            runtime = new LocalizationRuntime(config, registry, new LocalizationRuntimeOptions {
                LanguagePackJson = new[] { Document("pl", ("Play", "Graj")) } });
            var first = runtime.InitializeAsync("pl", new CancellationToken(true));
            while (!first.IsCompleted) yield return null;
            Assert.IsTrue(first.IsCanceled);
            yield return Wait(runtime.InitializeAsync("pl"));
            Assert.AreEqual("Graj", runtime.Get("Play"));
        }

        [Test]
        public void ManagedInstallUpdatesOnlyTheSamePackAndPreservesTheLastGoodFile()
        {
            string pl = Document("pl", ("Play", "Graj"));
            string Install(string json) => LocalizationLanguagePacks.Install(config, json, folder);
            Assert.Throws<FormatException>(() => Install(pl.Replace("Graj", "")));
            Assert.Throws<FormatException>(() => Install(pl.Replace("\"en\"", "\"fr-CA\"")));
            Assert.Throws<FormatException>(() => Install(pl.Replace("Polski", "<b>Polski</b>")));
            Assert.AreEqual("pl", Install(pl));
            string update = pl.Replace("Graj", "Zagraj");
            Assert.AreEqual("pl", Install(update));
            Assert.Throws<InvalidOperationException>(() => Install(pl.Replace("pl-test", "other")));
            Assert.Throws<FormatException>(() => Install(pl.Replace(config.MainChannelId, Guid.NewGuid().ToString("N"))));
            Assert.AreEqual(update, LocalizationLanguagePacks.Discover(folder).Single().read());
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void InstallCannotBreakAnExistingBatch()
        {
            string pl = Document("pl", ("Play", "Graj"));
            string Install(string json) => LocalizationLanguagePacks.Install(config, json, folder);
            Install(pl);
            string en = Document("en", ("Play", "Start"));
            Assert.Throws<InvalidOperationException>(() => Install(en.Replace("en-test", "pl-test")));
            var before = Directory.GetFiles(folder).Single();
            Assert.AreEqual(pl, File.ReadAllText(before));
            File.WriteAllText(Path.Combine(folder, "manual.slang.json"), en);
            Assert.Throws<InvalidOperationException>(() => Install(en));
            for (int i = 0; i < 30; i++) File.WriteAllText(Path.Combine(folder, i + ".slang.json"), "{}");
            string fr = Document("fr", ("Back", "Retour"));
            Assert.Throws<InvalidOperationException>(() => Install(fr));
            Assert.AreEqual(32, Directory.GetFiles(folder).Length);
            Assert.AreEqual("pl", Install(pl), "A replacement does not add to the file count.");
        }

        [Test]
        public void InstallCannotInvalidateTheFolderByCrossingTheByteLimit()
        {
            var large = Document("pl", ("Play", "Graj")).PadRight(LanguagePackFile.MaxBytes);
            foreach (string language in new[] { "pl", "es", "de", "it" })
                LocalizationLanguagePacks.Install(config, large.Replace("pl-test", language + "-test").Replace("\"pl\"", "\"" + language + "\""), folder);
            string en = Document("en", ("Play", "Start"));
            Assert.Throws<InvalidOperationException>(() => LocalizationLanguagePacks.Install(config, en, folder));
            Assert.AreEqual(4, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void ScansOnlyDirectPackFilesAndBoundsReadsBeforeParsing()
        {
            Directory.CreateDirectory(Path.Combine(folder, "ignored"));
            File.WriteAllText(Path.Combine(folder, "ignored", "pl.slang.json"), "{}");
            File.WriteAllText(Path.Combine(folder, "pl.json"), "{}");
            File.WriteAllBytes(Path.Combine(folder, "bad.SLANG.JSON"), new byte[] { 0xff });
            File.WriteAllBytes(Path.Combine(folder, "big.slang.json"), new byte[LanguagePackFile.MaxBytes + 1]);
            var files = LocalizationLanguagePacks.Discover(folder).ToArray();
            Assert.AreEqual(2, files.Length);
            Assert.Throws<System.Text.DecoderFallbackException>(() => files[0].read());
            Assert.Throws<FormatException>(() => files[1].read());
        }
    }
}
