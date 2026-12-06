using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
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

        [Test] public void ReplacesCacheAndDetectsDamage()
        {
            string path = Path.Combine(Path.GetTempPath(), "SL-Sheet-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.IsNull(PlayerSheetDownload.ReadCache(path));
                PlayerSheetDownload.SaveCache(path, "old");
                PlayerSheetDownload.SaveCache(path, "new");
                Assert.AreEqual("new", PlayerSheetDownload.ReadCache(path));
                File.AppendAllText(path, "damaged");
                Assert.IsNull(PlayerSheetDownload.ReadCache(path));
            }
            finally { File.Delete(path); }
        }

        [UnityTest] public IEnumerator DisabledConfigPerformsNoSheetRequests() => Wait(VerifyDisabled());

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

        [UnityTest] public IEnumerator RestartUsesOnlyValidatedUpdatesForTheSelectedTable() => Wait(VerifyRestart());

        private static async Task VerifyRestart()
        {
            const string address = "SimplyLocalizeTests/Lifecycle/Text";
            var folder = Path.Combine(Path.GetTempPath(), "SL-Sheets-" + Guid.NewGuid().ToString("N"));
            var config = LocalizationProjectConfig.Create(new[] { "en" });
            try
            {
                var set = config.Sets[0];
                set.AddEntry("menu/play", LocalizationEntryKind.Text, Id);
                set.AddEntry("padding");
                set.SetSources("en", new LocalizationSourceReference("resources", address, LocalizationSourceKind.TextTable),
                    new LocalizationSourceReference("other", "second", LocalizationSourceKind.TextTable));
                var registry = new LocalizationSourceRegistry();
                registry.Register("other", new OtherTable());
                config.PlayerSheets.Add(new PlayerSheetLink { Channel = config.MainChannelId, Set = set.Id,
                    Url = "https://docs.google.com/spreadsheets/d/example/edit#gid=17",
                    Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = address } } });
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
                var background = new LocalizationRuntime(config, registry, null, null, (_, __, ___) => {
                    started.TrySetResult(true); return reply.Task;
                }, folder);
                try
                {
                    await background.InitializeAsync();
                    Assert.AreEqual("Play", background.Get("menu/play"));
                    await started.Task;
                    reply.SetResult(Header + Id + ",menu/play,Staged,");
                    for (int i = 0; i < 120 && !Directory.Exists(folder); i++) await Task.Yield();
                    Assert.AreEqual("Play", background.Get("menu/play"));
                }
                finally { reply.TrySetResult(""); await background.ReleaseAsync(); }
                await Check(true, Header + Id + ",menu/play," + new string('s', 55) + ",", "Staged");
                await Check(true, null, "Staged");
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

        private sealed class OtherTable : ILocalizationSourceProvider
        {
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, true);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token) =>
                Task.FromResult(new LocalizationSourceLease(LocalizationSourceData.FromText(
                    new Dictionary<string, string> { ["padding"] = new string('x', 150) }), () => Task.CompletedTask));
        }
    }
}
