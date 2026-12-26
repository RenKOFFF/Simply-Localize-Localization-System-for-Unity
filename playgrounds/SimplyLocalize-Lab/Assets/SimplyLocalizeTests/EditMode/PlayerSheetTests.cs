using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SimplyLocalize.Editor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SimplyLocalize.Tests
{
    public class PlayerSheetTests
    {
        private const string Id = "12345678123412341234123456789abc";
        private const string Header = "EntryId,Key,en,ru\n";

        [TestCase("edit?usp=sharing#gid=17", "export?format=csv&gid=17")]
        [TestCase("pub?gid=17&single=true&output=csv", "pub?output=csv&single=true&gid=17")]
        public void NormalizesWorksheetWithoutCredentials(string suffix, string expected)
        {
            const string root = "https://docs.google.com/spreadsheets/d/example/";
            Assert.AreEqual(root + expected, PlayerSheetLink.CsvUrl(root + suffix));
            Assert.Throws<FormatException>(() => PlayerSheetLink.CsvUrl(root + "edit"));
        }

        [TestCase("docs.google.com/spreadsheets/d/test/edit#gid=17", "d/test/export?format=csv&gid=17")]
        [TestCase("d/test/edit#gid=17", "d/test/export?format=csv&gid=17")]
        [TestCase("test#gid=17", "d/test/export?format=csv&gid=17")]
        [TestCase("2PACX-test#gid=17", "d/e/2PACX-test/pub?output=csv&single=true&gid=17")]
        [TestCase("d/e/test/pub?output=csv", "d/e/test/pub?output=csv&single=true")]
        public void CompactAndFullInputsShareThePlayerUrl(string input, string tail)
        {
            Assert.That(PlayerSheetLink.CsvUrl(input), Is.EqualTo("https://docs.google.com/spreadsheets/" + tail));
        }

        [TestCase("d/abc/edit#gid=17", "abc#gid=17")]
        [TestCase("d/e/2PACX-abc/pub?output=csv&gid=42", "2PACX-abc#gid=42")]
        [TestCase("d/e/other/pub?output=csv", "e/other")]
        [TestCase("d/abc/export?format=csv&gid=0", "abc/export#gid=0")]
        [TestCase("d/abc/pub?output=csv&gid=17", "abc/pub#gid=17")]
        [TestCase("u/1/d/abc/edit#gid=7", "spreadsheets/u/1/d/abc#gid=7")]
        public void VisibleAddressCanBePastedAndCopied(string path, string compact)
        {
            var original = WorksheetAddress.Parse("https://docs.google.com/spreadsheets/" + path);
            Assert.That(original.Compact, Is.EqualTo(compact));
            var pasted = WorksheetAddress.Parse(compact);
            Assert.That(pasted.Document, Is.EqualTo(original.Document));
            Assert.That(pasted.Gid, Is.EqualTo(original.Gid));
            Assert.That(pasted.DownloadUrl, Is.EqualTo(original.DownloadUrl));
            Assert.That(pasted.FullLink, Is.EqualTo(original.IsCsv ? original.DownloadUrl : "https://docs.google.com/spreadsheets/" + path));
        }

        [Test] public void UsesStableIdAndLeavesMissingCellsForTheBuild()
        {
            var schema = new PlayerSheetSchema(new[] { "en", "ru" });
            schema.Add(Id, "New/Day", "ru", "День {0}");
            var values = schema.Read(Header + Id + ",Old/Day,,\"День, {0}\"", 5, out int matched);
            Assert.AreEqual(1, matched);
            Assert.AreEqual("День, {0}", values["ru"]["New/Day"]);
            Assert.IsEmpty(values["en"]);
            Assert.Throws<FormatException>(() => schema.Read(Header + Id + ",Day,,Missing parameter", 5, out _));
            Assert.Throws<FormatException>(() => schema.Read(Header + Id + ",A,,\n" + Id + ",B,,", 5, out _));
            Assert.Throws<FormatException>(() => schema.Read("<html>sign in</html>", 5, out _));
        }

        [Test] public void StreamedFingerprintMatchesExistingCacheFormat()
        {
            const string second = "abcd1234123412341234123456789abc";
            var schema = new PlayerSheetSchema(new[] { "ru", "en" });
            string value = new string('Я', 20000) + "🎮";
            schema.Add(second, "menu", "en", null);
            schema.Add(Id, "key", "ru", value);
            schema.Add(Id, "key", "en", "Play");
            string old = "2:en2:ru32:" + Id + "3:key2:en4:Play2:ru" + value.Length + ":" + value + "32:" + second + "4:menu2:en-1:";
            Assert.AreEqual(PlayerSheetDownload.Hash(old), schema.Fingerprint());
        }

        [Test] public void ReplacesCacheAndDetectsDamage()
        {
            string path = Path.Combine(Path.GetTempPath(), "SL-Sheet-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.IsNull(PlayerSheetDownload.ReadCache(path));
                PlayerSheetDownload.SaveCache(path, "old");
                PlayerSheetDownload.SaveCache(path, "new");
                Assert.AreEqual("new", PlayerSheetDownload.ReadCache(path));
                Assert.Throws<OperationCanceledException>(() => PlayerSheetDownload.SaveCache(path, "cancelled", token: new CancellationToken(true)));
                Assert.AreEqual("new", PlayerSheetDownload.ReadCache(path));
                File.AppendAllText(path, "damaged");
                Assert.IsNull(PlayerSheetDownload.ReadCache(path));
            }
            finally { File.Delete(path); }
        }

        [UnityTest] public IEnumerator DisabledConfigPerformsNoSheetRequests() => Wait(VerifyDisabled());

        [UnityTest] public IEnumerator ConcurrentSheetWorkersPreserveThreadOwnershipAndStagedUpdates() => Wait(VerifyWorkers());

        private static async Task VerifyWorkers()
        {
            int main = Environment.CurrentManagedThreadId;
            int worker = await PlayerSheetDownload.Run(() => Environment.CurrentManagedThreadId, default);
            Assert.AreNotEqual(main, worker);
            Assert.AreEqual(main, Environment.CurrentManagedThreadId);
            string folder = Path.Combine(Path.GetTempPath(), "SL-SheetWorkers-" + Guid.NewGuid().ToString("N"));
            var config = LocalizationProjectConfig.Create(new[] { "en" });
            try
            {
                var set = config.Sets[0];
                set.AddEntry("menu/play", LocalizationEntryKind.Text, Id);
                var source = new LocalizationSourceReference("addressables", "en/Menu", LocalizationSourceKind.TextTable, MigratedTable.Guid);
                set.SetSources("en", source);
                var link = new PlayerSheetLink { Channel = config.MainChannelId, Set = set.Id, Url = "test#gid=17",
                    Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = source.Address } } };
                config.PlayerSheets.Add(link);
                config.SheetUpdates = SheetUpdateMode.Background;
                var provider = new MigratedTable();
                var registry = new LocalizationSourceRegistry(false);
                registry.Register("addressables", provider);
                string path = Path.Combine(folder, link.CacheId + ".csv");
                var schema = new PlayerSheetSchema(new[] { "en" });
                schema.Add(Id, "menu/play", "en", "Play");
                string fingerprint = schema.Fingerprint();
                string Csv(string value) => Header + Id + ",menu/play," + value + ",";
                PlayerSheetDownload.SaveCache(path + ".next", Csv("First"), fingerprint);
                PlayerSheetUpdates Create(string value) => new(config, new LocalizationRuntimeOptions(), () => registry,
                    (_, __, ___) => Task.FromResult(Csv(value)), folder);
                var first = Create("Unused");
                await first.Prepare((_, __) => true, default);
                var update = first.ForSet(link.Channel, set.Id, "en");
                update.AddSource("en", source, new Dictionary<string, string> { ["menu/play"] = "Play" });
                var text = new Dictionary<string, LocalizationTextValue>();
                try { await update.ApplyAsync(text, 1, 13, new CancellationToken(true)); Assert.Fail("Cancelled merge succeeded."); }
                catch (OperationCanceledException) { }
                Assert.IsEmpty(text);
                Assert.IsFalse(File.Exists(path));
                Assert.AreEqual(Csv("First"), PlayerSheetDownload.ReadCache(path + ".next", fingerprint));

                async Task Stage(string value)
                {
                    var updates = Create(value);
                    await updates.Prepare((_, __) => true, default);
                    updates.StartRefresh(default);
                    await updates.Drain();
                }
                await Task.WhenAll(Stage("Second"), Stage("Third"));
                string next = PlayerSheetDownload.ReadCache(path + ".next", fingerprint);
                Assert.That(next, Is.EqualTo(Csv("Second")).Or.EqualTo(Csv("Third")));
                await update.ApplyAsync(text, 1, 13, default);
                Assert.AreEqual("First", text["menu/play"].Text);
                Assert.AreEqual(Csv("First"), PlayerSheetDownload.ReadCache(path, fingerprint));
                Assert.AreEqual(next, PlayerSheetDownload.ReadCache(path + ".next", fingerprint), "A newer staged result must survive.");
                Assert.IsEmpty(Directory.GetFiles(folder, "*.tmp"));
                Assert.AreEqual(0, provider.OutstandingLeases);
                Assert.IsFalse(provider.WrongThread);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [UnityTest] public IEnumerator BuildIndexValidatesNewCsvWithoutLoadingEveryLanguage() => Wait(VerifyIndex());

        private static async Task VerifyIndex()
        {
            const string second = "abcd1234123412341234123456789abc";
            var folder = Path.Combine(Path.GetTempPath(), "SL-Index-" + Guid.NewGuid().ToString("N"));
            var config = LocalizationProjectConfig.Create(new[] { "en", "ru" });
            try
            {
                var set = config.Sets[0];
                set.AddEntry("play", LocalizationEntryKind.Text, Id);
                set.AddEntry("score", LocalizationEntryKind.Text, second);
                set.SetSources("en", new LocalizationSourceReference("resources", "en/Menu", LocalizationSourceKind.TextTable));
                set.SetSources("ru", new LocalizationSourceReference("addressables", "ru/Menu", LocalizationSourceKind.TextTable, MigratedTable.Guid));
                config.SheetUpdates = SheetUpdateMode.WaitAtStartup;
                var link = new PlayerSheetLink { Channel = config.MainChannelId, Set = set.Id, Url = "test#gid=17",
                    Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = "en/Menu" },
                        new PlayerSheetLink.Column { Language = "ru", Address = "ru/Menu" } } };
                config.PlayerSheets.Add(link);
                var path = Path.Combine(folder, PlayerSheetSchema.IndexPath(link.CacheId));
                string english = "{\"translations\":{\"play\":\"Play {name}\",\"score\":\"Points {0}\"}}";
                string Source(LocalizationSourceReference source) => source.LoadKey == MigratedTable.Guid
                    ? "{\"translations\":{\"play\":\"Начать {0}\"}}" : english;
                PlayerSheetIndexBuild.Write(config, link, path, Source);
                Assert.That(File.ReadAllText(path), Does.Not.Contain("Points"));
                var ids = new Dictionary<string, string> { ["play"] = Id, ["score"] = second };
                var sources = link.ResolveSources(config.MainChannel, set);
                PlayerSheetSchema Read(LocalizationRuntimeOptions limits = null) =>
                    PlayerSheetSchema.ReadIndex(folder, link.CacheId, sources, ids, limits ?? new LocalizationRuntimeOptions());
                var schema = Read();
                Assert.That(schema, Is.Not.Null);
                string csv = Header + Id + ",OldKey,Start {name},Игра {0}\n" + second + ",score,,Счёт {0}";
                Assert.AreEqual("Счёт {0}", schema.Read(csv, 2, out _)["ru"]["score"]);
                Assert.Throws<FormatException>(() => schema.Read(csv.Replace("Игра {0}", "Игра {name}"), 2, out _));
                Assert.Throws<FormatException>(() => schema.Read(csv.Replace("Счёт {0}", "Счёт"), 2, out _));
                Assert.IsNull(Read(new LocalizationRuntimeOptions { MaxSourceCharacters = 5 }));
                Assert.IsNull(Read(new LocalizationRuntimeOptions { MaxTextEntries = 1 }));
                Assert.IsNull(Read(new LocalizationRuntimeOptions { MaxTextCharacters = 5 }));
                ids["play"] = second;
                Assert.IsNull(Read());
                ids["play"] = Id;
                sources["ru"] = new LocalizationSourceReference("addressables", "ru/Menu", LocalizationSourceKind.TextTable, second);
                Assert.IsNull(Read());
                sources = link.ResolveSources(config.MainChannel, set);
                english = english.Replace("Points", "Total");
                PlayerSheetIndexBuild.Write(config, link, path, Source);
                Assert.AreNotEqual(schema.Fingerprint(), Read().Fingerprint());

                var provider = new BundledTableProbe();
                var registry = new LocalizationSourceRegistry(false);
                registry.Register("resources", provider);
                registry.Register("addressables", provider);
                async Task Load(bool valid)
                {
                    var updates = new PlayerSheetUpdates(config, new LocalizationRuntimeOptions(), () => registry,
                        (_, __, ___) => Task.FromResult(valid ? csv : csv.Replace("Start {name}", "Start {1}")), folder, folder);
                    await updates.Prepare((_, __) => true, CancellationToken.None);
                    Assert.AreEqual(valid, updates.ForSet(link.Channel, link.Set, "en") != null);
                }
                await Load(true);
                await Load(false);
                Assert.AreEqual(0, provider.Loads);
                File.AppendAllText(path, "corruption");
                await Load(true);
                Assert.AreEqual(2, provider.Loads, "A damaged index must use both original sources.");
                PlayerSheetIndexBuild.Write(config, link, path, Source);
                registry.Register("resources", new TableProbe());
                await Load(true);
                Assert.AreEqual(3, provider.Loads, "A custom provider must bypass the bundled schema.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        private sealed class BundledTableProbe : TableProbe, IBundledTableProvider { }

        private class TableProbe : ILocalizationSourceProvider
        {
            public int Loads;
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token)
            {
                Loads++;
                var values = new Dictionary<string, string> { ["play"] = request.Language == "en" ? "Play {name}" : "Игра {0}" };
                return Task.FromResult(new LocalizationSourceLease(LocalizationSourceData.FromText(values)));
            }
        }

        private static IEnumerator Wait(Task task)
        {
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
        }

        private static async Task VerifyDisabled()
        {
            var config = LocalizationProjectConfig.Create(new[] { "en" });
            try
            {
                config.PlayerSheets.Add(new PlayerSheetLink());
                int requests = 0;
                var runtime = new LocalizationRuntime(config, null, null, null,
                    (_, __, ___) => { requests++; return Task.FromResult(""); }, null);
                try { await runtime.InitializeAsync(cancellationToken: CancellationToken.None); }
                finally { await runtime.ReleaseAsync(); }
                Assert.AreEqual(0, requests);
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        [UnityTest] public IEnumerator RestartUsesOnlyValidatedUpdatesForTheSelectedTable() => Wait(VerifyRestart(
            new LocalizationSourceReference("resources", "SimplyLocalizeTests/Lifecycle/Text", LocalizationSourceKind.TextTable)));

        [UnityTest] public IEnumerator MigratedTableUsesItsProviderForStagedAndImmediateUpdates() => Wait(VerifyRestart(
            new LocalizationSourceReference("addressables", "Migrated/en/Menu", LocalizationSourceKind.TextTable, MigratedTable.Guid)));

        private static async Task VerifyRestart(LocalizationSourceReference source)
        {
            var folder = Path.Combine(Path.GetTempPath(), "SL-Sheets-" + Guid.NewGuid().ToString("N"));
            var config = LocalizationProjectConfig.Create(new[] { "en" });
            try
            {
                var set = config.Sets[0];
                set.AddEntry("menu/play", LocalizationEntryKind.Text, Id);
                set.AddEntry("padding");
                set.SetSources("en", source,
                    new LocalizationSourceReference("other", "second", LocalizationSourceKind.TextTable));
                var registry = new LocalizationSourceRegistry();
                registry.Register("other", new OtherTable());
                var migrated = new MigratedTable();
                registry.Register("addressables", migrated);
                config.PlayerSheets.Add(new PlayerSheetLink { Channel = config.MainChannelId, Set = set.Id,
                    Url = "https://docs.google.com/spreadsheets/d/example/edit#gid=17",
                    Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = source.Address } } });
                async Task Check(bool enabled, string response, string expected)
                {
                    config.SheetUpdates = enabled ? SheetUpdateMode.WaitAtStartup : SheetUpdateMode.Off;
                    int requests = 0;
                    Task<string> Fetch(string url, Stopwatch watch, CancellationToken token)
                    {
                        requests++;
                        return response == null ? Task.FromException<string>(new IOException("Offline fixture")) : Task.FromResult(response);
                    }
                    var runtime = new LocalizationRuntime(config, registry, new LocalizationRuntimeOptions { MaxTextCharacters = 190 }, null, Fetch, folder);
                    try
                    {
                        await runtime.InitializeAsync();
                        Assert.AreEqual(expected, runtime.Get("menu/play"));
                        await runtime.ReloadAsync();
                        Assert.AreEqual(expected, runtime.Get("menu/play"));
                        Assert.AreEqual(enabled ? 1 : 0, requests);
                    }
                    finally { await runtime.ReleaseAsync(); }
                }
                config.SheetUpdates = SheetUpdateMode.Background;
                var reply = new TaskCompletionSource<string>();
                var started = new TaskCompletionSource<bool>();
                string staged = Path.Combine(folder, config.PlayerSheets[0].CacheId + ".csv.next");
                var background = new LocalizationRuntime(config, registry, null, null, (_, __, ___) => {
                    started.TrySetResult(true); return reply.Task;
                }, folder);
                try
                {
                    await background.InitializeAsync();
                    Assert.AreEqual("Play", background.Get("menu/play"));
                    await started.Task;
                    reply.SetResult(Header + Id + ",menu/play,Staged,");
                    var timeout = Stopwatch.StartNew();
                    while (!File.Exists(staged) && timeout.ElapsedMilliseconds < 10000) await Task.Yield();
                    Assert.AreEqual("Play", background.Get("menu/play"));
                }
                finally { reply.TrySetResult(""); await background.ReleaseAsync(); }
                Assert.That(File.Exists(staged), Is.True);
                await Check(true, Header + Id + ",menu/play," + new string('s', 55) + ",", "Staged");
                File.WriteAllBytes(staged, new byte[] { 0xff, 0xc0, 0x80 });
                await Check(true, null, "Staged");
                config.SheetUpdates = SheetUpdateMode.Background;
                var repair = new PlayerSheetUpdates(config, new LocalizationRuntimeOptions(), () => registry,
                    (_, __, ___) => Task.FromResult(Header + Id + ",menu/play,Recovered,"), folder);
                await repair.Prepare((_, __) => true, CancellationToken.None);
                repair.StartRefresh(CancellationToken.None);
                await repair.Drain();
                await Check(true, null, "Recovered");
                File.Delete(Directory.GetFiles(folder, "*.csv")[0]);
                await Check(true, null, "Play");
                await Check(true, Header + Id + ",menu/play,Start,", "Start");
                await Check(true, Header + Id + ",menu/play,New,", "New");
                await Check(true, Header + Id + ",menu/play,Start,", "Start");
                await Check(true, Header + Id + ",menu/play,Invalid {0},", "Start");
                await Check(true, Header + Id + ",menu/play," + new string('s', 55) + ",", "Start");
                await Check(false, null, "Play");
                await Check(true, null, "Start");
                var cached = Directory.GetFiles(folder, "*.csv");
                Assert.AreEqual(1, cached.Length);
                File.AppendAllText(cached[0], "truncated");
                await Check(true, null, "Play");
                Assert.AreEqual(0, migrated.OutstandingLeases);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
                if (Directory.Exists(folder))
                {
                    foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
                    Directory.Delete(folder);
                }
            }
        }

        private sealed class MigratedTable : ILocalizationSourceProvider
        {
            public const string Guid = "76543218765443211234567890abcdef";
            private readonly int owner = Environment.CurrentManagedThreadId;
            public bool WrongThread;
            public int OutstandingLeases;
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token)
            {
                if (request.Source.LoadKey != Guid) throw new InvalidOperationException("Expected the migrated asset GUID.");
                WrongThread |= Environment.CurrentManagedThreadId != owner;
                OutstandingLeases++;
                var data = LocalizationSourceData.FromText(new Dictionary<string, string> { ["menu/play"] = "Play" });
                return Task.FromResult(new LocalizationSourceLease(data, () =>
                {
                    WrongThread |= Environment.CurrentManagedThreadId != owner;
                    OutstandingLeases--;
                    return Task.CompletedTask;
                }));
            }
        }

        private sealed class OtherTable : ILocalizationSourceProvider
        {
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, true);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token) =>
                Task.FromResult(new LocalizationSourceLease(LocalizationSourceData.FromText(
                    new Dictionary<string, string> { ["padding"] = new string('x', 150) }), () => Task.CompletedTask));
        }
    }
}
