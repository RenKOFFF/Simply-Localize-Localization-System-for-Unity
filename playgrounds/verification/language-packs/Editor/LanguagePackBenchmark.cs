using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SimplyLocalize;
using UnityEditor;
using Debug = UnityEngine.Debug;

// Editor microbenchmark. Keep I/O, the renderer and network out of the timings.
public sealed class LanguagePackBenchmark : ILocalizationSourceProvider
{
    private LocalizationSourceData data;
    public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
    public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token) =>
        Task.FromResult(new LocalizationSourceLease(data));

    public static async void Run()
    {
        try
        {
            var config = LocalizationProjectConfig.Create(new[] { "en" });
            var set = config.Sets[0];
            set.AddEntries(Enumerable.Range(0, 10000).Select(x => new LocalizationEntryDefinition("Line" + x, LocalizationEntryKind.Text)));
            set.SetSources("en", new LocalizationSourceReference("bench", "table", LocalizationSourceKind.TextTable));
            var provider = new LanguagePackBenchmark {
                data = LocalizationSourceData.FromText(set.Entries.ToDictionary(e => e.Key, e => "Original " + e.Key))
            };
            var registry = new LocalizationSourceRegistry(false);
            registry.Register("bench", provider);
            string json = JsonConvert.SerializeObject(new {
                schemaVersion = 1, mode = "add", projectId = config.MainChannelId, packId = "bench",
                language = "pl", fallback = "en", displayName = "Polski",
                sets = new[] { new { setId = set.Id, entries = set.Entries.Select(e => new { entryId = e.Id, value = "Translated " + e.Key }) } }
            });
            var options = new LocalizationRuntimeOptions { LanguagePackJson = new[] { json } };
            for (int i = 0; i < 6; i++)
            {
                foreach (bool enabled in new[] { false, true })
                {
                    config.EnableLanguagePacks = enabled;
                    var clock = Stopwatch.StartNew();
                    var runtime = new LocalizationRuntime(config, registry, options);
                    try
                    {
                        double ctor = clock.Elapsed.TotalMilliseconds;
                        clock.Restart();
                        await runtime.InitializeAsync("en");
                        double init = clock.Elapsed.TotalMilliseconds;
                        clock.Restart();
                        if (enabled) await runtime.SwitchLanguageAsync("pl");
                        else await runtime.ReloadAsync();
                        double prepare = clock.Elapsed.TotalMilliseconds;
                        if (runtime.Get("Line42") != (enabled ? "Translated " : "Original ") + "Line42")
                            throw new InvalidOperationException("Unexpected translation");
                        int sum = 0;
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        clock.Restart();
                        for (int j = 0; j < 100000; j++) sum += runtime.Get("Line42").Length;
                        double reads = clock.Elapsed.TotalMilliseconds;
                        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                        Debug.Log(FormattableString.Invariant($"PACK_BENCH enabled={enabled} n={i} ctorMs={ctor:F2} initMs={init:F2} prepareMs={prepare:F2} read100kMs={reads:F2} allocatedBytes={bytes} sum={sum}"));
                    }
                    finally { await runtime.ReleaseAsync(); }
                    await Task.Yield();
                }
            }
            UnityEngine.Object.DestroyImmediate(config);
            EditorApplication.Exit(0);
        }
        catch (Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }
}
