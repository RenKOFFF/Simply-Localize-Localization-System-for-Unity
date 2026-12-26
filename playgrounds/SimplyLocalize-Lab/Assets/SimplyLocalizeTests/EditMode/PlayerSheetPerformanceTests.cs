using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace SimplyLocalize.Tests
{
    public class PlayerSheetPerformanceTests
    {
        [UnityTest, Category("Performance")]
        public IEnumerator MeasureSheetStartup()
        {
            var task = Measure();
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
        }

        private static async Task Measure()
        {
            const int count = 10000;
            var folder = Path.Combine(Path.GetTempPath(), "SL-SheetPerf-" + Guid.NewGuid().ToString("N"));
            var config = LocalizationProjectConfig.Create(new[] { "en" });
            try
            {
                var set = config.Sets[0];
                var entries = new List<LocalizationEntryDefinition>(count);
                var text = new Dictionary<string, string>(count);
                var csv = new StringBuilder("EntryId,Key,en\n");
                for (int i = 0; i < count; i++)
                {
                    string key = "menu/" + i;
                    var entry = new LocalizationEntryDefinition(key, LocalizationEntryKind.Text);
                    entries.Add(entry);
                    text.Add(key, "Original " + i);
                    csv.Append(entry.Id).Append(',').Append(key).Append(",Translation ").Append(i).Append('\n');
                }
                set.AddEntries(entries);
                set.SetSources("en", new LocalizationSourceReference("resources", "en/Menu", LocalizationSourceKind.TextTable));
                config.PlayerSheets.Add(new PlayerSheetLink { Channel = config.MainChannelId, Set = set.Id, Url = "test#gid=17",
                    Columns = new[] { new PlayerSheetLink.Column { Language = "en", Address = "en/Menu" } } });
                var registry = new LocalizationSourceRegistry(false);
                registry.Register("resources", new Table(text));
                var response = Task.FromResult(csv.ToString());
                string path = Path.Combine(folder, config.PlayerSheets[0].CacheId + ".csv");
                for (int sample = 0; sample < 4; sample++)
                {
                    if (File.Exists(path)) File.Delete(path);
                    await Run(SheetUpdateMode.WaitAtStartup, "fresh", sample);
                    Assert.That(File.Exists(path), Is.True);
                    await Run(SheetUpdateMode.Background, "cache", sample);
                }

                async Task Run(SheetUpdateMode mode, string source, int sample)
                {
                    config.SheetUpdates = mode;
                    var runtime = new LocalizationRuntime(config, registry, null, null, (_, __, ___) => response, folder);
                    try
                    {
                        var main = new MainThreadTimer();
                        Task start = null;
                        var wall = Stopwatch.StartNew();
                        main.Measure(() => start = runtime.InitializeAsync());
                        await start;
                        wall.Stop();
                        Assert.AreEqual("Translation 9999", runtime.Get("menu/9999"));
                        TestContext.WriteLine(FormattableString.Invariant(
                            $"Sheets rows={count} source={source} sample={sample} main_ms={main.Total:F3} max_callback_ms={main.Longest:F3} elapsed_ms={wall.Elapsed.TotalMilliseconds:F3}"));
                    }
                    finally { await runtime.ReleaseAsync(); }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        // Include initialization and its continuations, excluding time queued between Editor ticks.
        private sealed class MainThreadTimer : SynchronizationContext
        {
            private readonly SynchronizationContext editor = Current;
            public double Total, Longest;
            public override void Post(SendOrPostCallback action, object state) => editor.Post(_ => Measure(() => action(state)), null);
            public void Measure(Action action)
            {
                var previous = Current;
                SetSynchronizationContext(this);
                var watch = Stopwatch.StartNew();
                try { action(); }
                finally
                {
                    double ms = watch.Elapsed.TotalMilliseconds;
                    Total += ms;
                    Longest = Math.Max(Longest, ms);
                    SetSynchronizationContext(previous);
                }
            }
        }

        private sealed class Table : ILocalizationSourceProvider
        {
            private readonly LocalizationSourceData data;
            internal Table(Dictionary<string, string> text) => data = LocalizationSourceData.FromText(text);
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token) =>
                Task.FromResult(new LocalizationSourceLease(data));
        }
    }
}
