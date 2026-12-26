using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;
using UnityEngine;
using UnityEngine.TestTools;

namespace SimplyLocalize.Tests
{
    public class ChannelRuntimeTests
    {
        private LocalizationProjectConfig config;
        private readonly List<LocalizationRuntime> runtimes = new();
        private readonly List<LocalizationChannelLease> retained = new();
        private readonly List<LocalizationSetLease> registrations = new();
        private Probe provider;
        private string mainSet, voice, voiceSet, independent;
        private LocalizationEntryReference mainEntry;
        private static IEnumerator Done(Task task, bool success = true)
        {
            float deadline = Time.realtimeSinceStartup + 10;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Channel operation did not drain.");
            if (success) Assert.That(task.IsCompletedSuccessfully, Is.True, task.Exception?.ToString());
        }
        [UnityTearDown] public IEnumerator Cleanup()
        {
            foreach (var runtime in runtimes) yield return Done(runtime.ReleaseAsync());
            foreach (var lease in retained) yield return Done(lease.ReleaseAsync());
            foreach (var lease in registrations) yield return Done(lease.ReleaseAsync());
            runtimes.Clear(); retained.Clear(); registrations.Clear();
            if (config != null) UnityEngine.Object.DestroyImmediate(config);
            if (provider != null) Assert.That(provider.Active, Is.Zero, "All source owners must be returned.");
        }
        private LocalizationRuntime Create(bool channels = false, LocalizationRuntimeOptions options = null)
        {
            config = LocalizationProjectConfig.Create(new[] { "en", "ru", "fr" });
            var common = config.Sets[0]; mainSet = common.Id;
            mainEntry = new(config.MainChannelId, common.AddEntry("key").Id); common.AddEntry("fallback"); AddSources(common, "main");
            if (channels)
            {
                var voiceDefinition = config.AddChannel("Voice", new[] { "en", "ru" }); voiceDefinition.Mode = LocalizationChannelMode.FollowMain;
                var voiceContent = config.AddSet("Voice content"); voiceContent.AddEntry("key"); voiceContent.AddEntry("fallback"); AddSources(voiceContent, "voice");
                voice = voiceDefinition.Id; voiceSet = voiceContent.Id; voiceDefinition.IncludeSet(voiceSet, true);
                var independentDefinition = config.AddChannel("Independent", new[] { "en", "ru" });
                independent = independentDefinition.Id; independentDefinition.IncludeSet(mainSet, true);
            }
            provider = new Probe(); return CreateRuntime(options);
        }
        private LocalizationRuntime CreateRuntime(LocalizationRuntimeOptions options = null)
        {
            var registry = new LocalizationSourceRegistry(false); registry.Register("probe", provider);
            var runtime = new LocalizationRuntime(config, registry, options); runtimes.Add(runtime); return runtime;
        }
        private static void AddSources(LocalizationContentSet set, string address)
        {
            foreach (string language in new[] { "en", "ru", "fr" }) set.SetSources(language, new LocalizationSourceReference("probe", address + "/" + language, LocalizationSourceKind.TextTable));
        }
        private static string Text(LocalizationRuntime runtime, string channel = null, string key = "key", string set = null)
        { Assert.That(runtime.GetChannel(channel).TryGetText(key, out var value, set), Is.True); return value.Text; }

        [UnityTest] public IEnumerator LinkedChannelsPublishTogetherAndIndependentChannelDoesNotLoad()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync());
            int events = 0; var independentState = runtime.GetChannel(independent); provider.Loads.Clear();
            runtime.Changed += (r, changed) =>
            {
                events++; Assert.That(changed, Is.EquivalentTo(new[] { config.MainChannelId, voice }));
                Assert.That(Text(r), Is.EqualTo("main/ru")); Assert.That(Text(r, voice), Is.EqualTo("voice/ru"));
                Assert.That(r.GetChannel(independent), Is.SameAs(independentState));
            };
            yield return Done(runtime.SwitchLanguageAsync("ru")); Assert.That(events, Is.EqualTo(1));
            Assert.That(provider.Loads.Count(s => s == "main/en"), Is.EqualTo(1), "Only Main's fallback, not the independent channel, reloads.");
        }
        [UnityTest] public IEnumerator IndependentSwitchLeavesMainAndFollowerUntouched()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync());
            var main = runtime.GetChannel(); var follower = runtime.GetChannel(voice);
            yield return Done(runtime.SwitchLanguageAsync(independent, "ru"));
            Assert.That(Text(runtime, independent), Is.EqualTo("main/ru")); Assert.That(runtime.GetChannel(), Is.SameAs(main)); Assert.That(runtime.GetChannel(voice), Is.SameAs(follower));
            Assert.Throws<InvalidOperationException>(() => runtime.SwitchLanguageAsync(voice, "ru"));
        }
        [UnityTest] public IEnumerator MissingFollowerLanguageUsesItsDefaultAndRecordsRequestedLanguage()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync()); yield return Done(runtime.SwitchLanguageAsync("fr"));
            var follower = runtime.GetChannel(voice);
            Assert.That(follower.RequestedLanguage, Is.EqualTo("fr")); Assert.That(follower.ResolvedLanguage, Is.EqualTo("en"));
            Assert.That(follower.TryGetText("key", out var value), Is.True);
            Assert.That(value.Language, Is.EqualTo("en")); Assert.That(value.RequestedLanguage, Is.EqualTo("fr"));
        }
        [UnityTest] public IEnumerator FailedFollowerKeepsEveryPublishedParticipantAndRetryWorks()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync());
            var main = runtime.GetChannel(); var follower = runtime.GetChannel(voice); int owners = provider.Active;
            provider.Failure = "voice/ru";
            var failed = runtime.SwitchLanguageAsync("ru"); yield return Done(failed, false);
            Assert.That(failed.Exception.ToString(), Does.Contain("injected"));
            Assert.That(runtime.GetChannel(), Is.SameAs(main)); Assert.That(runtime.GetChannel(voice), Is.SameAs(follower)); Assert.That(provider.Active, Is.EqualTo(owners));
            provider.Failure = null; yield return Done(runtime.SwitchLanguageAsync("ru")); Assert.That(Text(runtime), Is.EqualTo("main/ru"));
        }
        [UnityTest] public IEnumerator NewestRequestWinsWithoutStartingSupersededQueuedCandidates()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync());
            provider.Delay = "main/ru"; var old = runtime.SwitchLanguageAsync("ru");
            var superseded = runtime.SwitchLanguageAsync("fr"); var latest = runtime.SwitchLanguageAsync("en");
            Assert.That(old.IsCompleted, Is.False); Assert.That(latest.IsCompleted, Is.False);
            provider.Complete(); yield return Done(old, false); yield return Done(superseded, false); yield return Done(latest);
            Assert.That(old.IsCanceled, Is.True); Assert.That(superseded.IsCanceled, Is.True);
            Assert.That(provider.Loads, Does.Not.Contain("main/fr")); Assert.That(Text(runtime), Is.EqualTo("main/en"));
        }
        [UnityTest] public IEnumerator SelectingCurrentLanguageKeepsSnapshotsAndDoesNotReadOrNotify()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync());
            var main = runtime.GetChannel(); var follower = runtime.GetChannel(voice);
            int loads = provider.Loads.Count, owners = provider.Active, changes = 0;
            runtime.Changed += (_, _) => changes++;
            provider.Suffix = " changed externally";
            yield return Done(runtime.SwitchLanguageAsync("EN"));
            Assert.That(runtime.GetChannel(), Is.SameAs(main)); Assert.That(runtime.GetChannel(voice), Is.SameAs(follower));
            Assert.That(provider.Loads.Count, Is.EqualTo(loads)); Assert.That(provider.Active, Is.EqualTo(owners));
            Assert.That(changes, Is.Zero); Assert.That(Text(runtime), Is.EqualTo("main/en"));
            yield return Done(runtime.ReloadAsync(voice));
            Assert.That(Text(runtime), Is.EqualTo("main/en changed externally")); Assert.That(changes, Is.EqualTo(1));
            Assert.That(runtime.GetChannel(voice), Is.Not.SameAs(follower));
        }
        [UnityTest] public IEnumerator SelectingCurrentLanguageDrainsOlderSwitchWithoutReloadingCurrentData()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync());
            var before = runtime.GetChannel(); int owners = provider.Active, changes = 0;
            runtime.Changed += (_, _) => changes++;
            provider.Delay = "main/ru"; var old = runtime.SwitchLanguageAsync("ru"); int loads = provider.Loads.Count;
            var currentLanguage = runtime.SwitchLanguageAsync("en");
            Assert.That(currentLanguage.IsCompleted, Is.False);
            provider.Complete(); yield return Done(old, false); yield return Done(currentLanguage);
            Assert.That(old.IsCanceled, Is.True); Assert.That(runtime.GetChannel(), Is.SameAs(before));
            Assert.That(provider.Loads.Count, Is.EqualTo(loads)); Assert.That(provider.Active, Is.EqualTo(owners));
            Assert.That(changes, Is.Zero);
        }
        [UnityTest] public IEnumerator CancelledCurrentLanguageSelectionStillReportsCancellation()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); int loads = provider.Loads.Count;
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            var operation = runtime.SwitchLanguageAsync("en", cancel.Token); yield return Done(operation, false);
            Assert.That(operation.IsCanceled, Is.True); Assert.That(provider.Loads.Count, Is.EqualTo(loads));
        }
        [UnityTest] public IEnumerator CancelledPreparationPreservesOldStateAndCleansLateResult()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); var before = runtime.GetChannel(); int owners = provider.Active;
            provider.Delay = "main/ru"; using var cancellation = new CancellationTokenSource();
            var operation = runtime.SwitchLanguageAsync("ru", cancellation.Token); cancellation.Cancel();
            Assert.That(operation.IsCompleted, Is.False); provider.Complete(); yield return Done(operation, false);
            Assert.That(operation.IsCanceled, Is.True); Assert.That(runtime.GetChannel(), Is.SameAs(before)); Assert.That(provider.Active, Is.EqualTo(owners));
        }
        [UnityTest] public IEnumerator ReleaseWaitsForUncancelablePreparationAndIsIdempotent()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); provider.Delay = "main/ru";
            var switching = runtime.SwitchLanguageAsync("ru"); var closing = runtime.ReleaseAsync();
            Assert.That(closing.IsCompleted, Is.False); Assert.That(runtime.ReleaseAsync(), Is.SameAs(closing));
            provider.Complete(); yield return Done(switching, false); yield return Done(closing);
            Assert.That(switching.IsCanceled, Is.True); Assert.That(provider.Active, Is.Zero);
            Assert.Throws<ObjectDisposedException>(() => runtime.GetChannel());
        }
        [UnityTest] public IEnumerator TwoRuntimesAndAuthoringChangesAreIsolated()
        {
            var first = Create(true); var second = CreateRuntime();
            yield return Done(first.InitializeAsync()); yield return Done(second.InitializeAsync());
            config.Sets[0].SetSources("ru", new LocalizationSourceReference("probe", "changed", LocalizationSourceKind.TextTable));
            config.Sets[0].RenameEntry(mainEntry.EntryId, "renamed");
            yield return Done(first.SwitchLanguageAsync("ru"));
            Assert.That(Text(first), Is.EqualTo("main/ru")); Assert.That(Text(second), Is.EqualTo("main/en"));
            Assert.That(first.TryGetText(mainEntry, out var value), Is.True); Assert.That(value.Text, Is.EqualTo("main/ru"));
            yield return Done(first.ReleaseAsync()); Assert.That(Text(second), Is.EqualTo("main/en"));
        }
        [UnityTest] public IEnumerator FailedInitializationPublishesNothingAndCanRetry()
        {
            var runtime = Create(true); provider.Failure = "voice/en"; int changes = 0; runtime.Changed += (_, _) => changes++;
            var failed = runtime.InitializeAsync(); yield return Done(failed, false); _ = failed.Exception;
            Assert.That(runtime.IsInitialized, Is.False); Assert.That(changes, Is.Zero); Assert.That(provider.Active, Is.Zero);
            Assert.Throws<InvalidOperationException>(() => runtime.GetChannel());
            provider.Failure = null; yield return Done(runtime.InitializeAsync()); Assert.That(changes, Is.EqualTo(1));
        }
        [UnityTest] public IEnumerator ObserverFailureDoesNotRollBackOrPreventOtherSubscribers()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); int errors = 0; int observed = 0;
            runtime.ObserverError += _ => errors++;
            runtime.Changed += (_, _) => throw new InvalidOperationException("subscriber probe");
            runtime.Changed += (r, _) => { observed++; Assert.That(Text(r), Is.EqualTo("main/ru")); };
            yield return Done(runtime.SwitchLanguageAsync("ru")); Assert.That(errors, Is.EqualTo(1)); Assert.That(observed, Is.EqualTo(1));
        }
        [UnityTest] public IEnumerator RetainedOldStateSurvivesSwitchAndRuntimeRelease()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); var owner = runtime.GetChannel().Retain(); retained.Add(owner);
            yield return Done(runtime.SwitchLanguageAsync("ru")); yield return Done(runtime.ReleaseAsync());
            Assert.That(provider.Active, Is.EqualTo(1)); Assert.That(owner.Snapshot.TryGetText("key", out var value), Is.True); Assert.That(value.Text, Is.EqualTo("main/en"));
            var before = owner.Snapshot; yield return Done(owner.ReleaseAsync());
            Assert.Throws<ObjectDisposedException>(() => before.TryGetText("key", out _)); Assert.That(provider.Active, Is.Zero);
        }
        [UnityTest] public IEnumerator FallbackResultKeepsItsLanguageAndReadyReadsNeverLoad()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync("ru")); int loads = provider.Loads.Count;
            for (int i = 0; i < 100; i++)
            {
                Assert.That(runtime.GetChannel().TryGetText("fallback", out var fallback), Is.True);
                Assert.That(fallback.Language, Is.EqualTo("en")); Assert.That(fallback.RequestedLanguage, Is.EqualTo("ru"));
                Assert.That(runtime.TryGetText(mainEntry, out var primary), Is.True); Assert.That(primary.Language, Is.EqualTo("ru"));
            }
            Assert.That(provider.Loads.Count, Is.EqualTo(loads));
        }
        [Test] public void PublicRequestsFreezeEvenReadOnlyViewsOfMutableKeys()
        {
            var source = new LocalizationSourceReference("tables", "text", LocalizationSourceKind.TextTable);
            var keys = new List<string> { "b", "A", "b", "a" };
            var request = new LocalizationSourceRequest(source, "en", keys.AsReadOnly());
            keys.Clear();
            Assert.That(request.RequestedKeys, Is.EqualTo(new[] { "b", "A", "a" }));
            Assert.Throws<NotSupportedException>(() => ((IList<string>)request.RequestedKeys)[0] = "changed");
            Assert.Throws<ArgumentException>(() => new LocalizationSourceRequest(source, "en", new[] { "a", "" }));
            Assert.That(new LocalizationSourceRequest(source, "en").RequestedKeys, Is.Null);
            Assert.That(new LocalizationSourceRequest(source, "en", keys).RequestedKeys, Is.Empty);
        }

        [UnityTest] public IEnumerator RequestsReuseKeysByKindAcrossTablesFallbacksAndReloads()
        {
            config = LocalizationProjectConfig.Create(new[] { "en", "ru" });
            var set = config.Sets[0];
            var title = set.AddEntry("title");
            set.AddEntry("icon", LocalizationEntryKind.Asset);
            set.AddEntry("caption");
            var tables = new TableProbe();
            foreach (string language in new[] { "ru", "en" })
            {
                set.SetSources(language,
                    new LocalizationSourceReference("tables", language + "/title", LocalizationSourceKind.TextTable),
                    new LocalizationSourceReference("tables", language + "/caption", LocalizationSourceKind.TextTable),
                    new LocalizationSourceReference("tables", language + "/icon", LocalizationSourceKind.AssetTable));
                tables.Data.Add(language + "/title", LocalizationSourceData.FromText(new Dictionary<string, string>
                    { ["title"] = language, ["icon"] = "wrong kind", ["extra"] = "unknown" }));
                tables.Data.Add(language + "/caption", LocalizationSourceData.FromText(new Dictionary<string, string>
                    { ["caption"] = language == "en" ? "English" : "" }));
                tables.Data.Add(language + "/icon", LocalizationSourceData.FromAssets(new Dictionary<string, UnityEngine.Object>
                    { ["icon"] = language == "en" ? config : null, ["title"] = config }));
            }
            var runtime = CreateTableRuntime(tables);
            set.RenameEntry(title.Id, "unpublished");
            yield return Done(runtime.InitializeAsync("ru"));
            yield return Done(runtime.ReloadAsync());
            Assert.That(tables.Requests, Has.Count.EqualTo(12));
            var text = tables.Requests[0].RequestedKeys;
            var assets = tables.Requests[2].RequestedKeys;
            Assert.That(text, Is.EqualTo(new[] { "title", "caption" }));
            Assert.That(assets, Is.EqualTo(new[] { "icon" }));
            Assert.Throws<NotSupportedException>(() => ((IList<string>)text).Clear());
            foreach (var request in tables.Requests)
                Assert.That(request.RequestedKeys, Is.SameAs(request.Source.Kind == LocalizationSourceKind.TextTable ? text : assets));
            Assert.That(runtime.Get("title"), Is.EqualTo("ru"));
            Assert.That(runtime.Get("caption"), Is.EqualTo("English"));
            Assert.That(runtime.GetChannel().TryGetText("icon", out _), Is.False);
            Assert.That(runtime.GetChannel().TryGetText("extra", out _), Is.False);
            Assert.That(runtime.GetChannel().TryGetAsset("title", out _), Is.False);
            Assert.That(runtime.GetAsset<LocalizationProjectConfig>("icon"), Is.SameAs(config));

            var before = runtime.GetChannel();
            tables.Data["ru/caption"] = tables.Data["ru/title"];
            var failed = runtime.ReloadAsync();
            yield return Done(failed, false);
            Assert.That(failed.Exception.ToString(), Does.Contain("Multiple sources"));
            Assert.That(runtime.GetChannel(), Is.SameAs(before));
        }

        [Test, Category("Performance")]
        public void MeasureMultiTableSetPreparation()
        {
            const int keyCount = 10000, tableCount = 4;
            config = LocalizationProjectConfig.Create(new[] { "en", "ru" });
            var set = config.Sets[0];
            var tables = new TableProbe();
            set.AddEntries(Enumerable.Range(0, keyCount).Select(i => new LocalizationEntryDefinition("key" + i, LocalizationEntryKind.Text)));
            foreach (string language in new[] { "ru", "en" })
            {
                var sources = new LocalizationSourceReference[tableCount];
                for (int table = 0; table < tableCount; table++)
                {
                    string address = language + "/" + table;
                    sources[table] = new LocalizationSourceReference("tables", address, LocalizationSourceKind.TextTable);
                    var entries = new Dictionary<string, string>();
                    for (int i = table; i < keyCount; i += tableCount)
                        if (language == "en" || i < keyCount / 2) entries.Add("key" + i, language + i);
                    tables.Data.Add(address, LocalizationSourceData.FromText(entries));
                }
                set.SetSources(language, sources);
            }

            var runtime = CreateTableRuntime(tables);
            // Prebuilt data and synchronous provider isolate the channel work from JSON parsing and disk I/O.
            Assert.That(runtime.InitializeAsync("ru").IsCompletedSuccessfully, Is.True);
            Assert.That(runtime.ReloadAsync().IsCompletedSuccessfully, Is.True);
            var timer = new System.Diagnostics.Stopwatch();
            for (int sample = 0; sample < 7; sample++)
            {
                tables.Requests.Clear();
                timer.Restart();
                var reload = runtime.ReloadAsync();
                timer.Stop();
                Assert.That(reload.IsCompletedSuccessfully, Is.True, reload.Exception?.ToString());
                Assert.That(tables.Requests.Count, Is.EqualTo(2 * tableCount));
                Assert.That(tables.Requests.All(request => request.RequestedKeys.Count == keyCount), Is.True);
                Assert.That(runtime.Get("key4999"), Is.EqualTo("ru4999"));
                Assert.That(runtime.Get("key5000"), Is.EqualTo("en5000"));
                TestContext.WriteLine(FormattableString.Invariant($"Reload(10000 keys, 4 ru + 4 en) {timer.Elapsed.TotalMilliseconds:F3} ms, {tables.Requests.Count} requests"));
            }
        }

        private LocalizationRuntime CreateTableRuntime(TableProbe tables)
        {
            var registry = new LocalizationSourceRegistry(false);
            registry.Register("tables", tables);
            var runtime = new LocalizationRuntime(config, registry);
            runtimes.Add(runtime);
            return runtime;
        }

        private sealed class TableProbe : ILocalizationSourceProvider
        {
            internal readonly Dictionary<string, LocalizationSourceData> Data = new();
            internal readonly List<LocalizationSourceRequest> Requests = new();
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token)
            {
                Requests.Add(request);
                return Task.FromResult(new LocalizationSourceLease(Data[request.Source.Address]));
            }
        }

        private string AddOptionalSet()
        {
            var set = config.AddSet("Optional"); set.AddEntry("key"); AddSources(set, "optional"); config.MainChannel.IncludeSet(set.Id); return set.Id;
        }
        [UnityTest] public IEnumerator DiagnosticsReadsOnlyCommittedStateAndDoesNotActivateASet()
        {
            Create();
            string otherId = AddOptionalSet();
            var other = config.Sets.Single(s => s.Id == otherId).Entries.Single();
            var entry = config.Sets[0].Entries.Single(e => e.Key == "fallback");
            var runtime = CreateRuntime();
            yield return Done(runtime.InitializeAsync("ru"));
            int owners = provider.Active, loads = provider.Loads.Count;
            var result = EntryDiagnostics.Live(runtime, config.MainChannelId, mainSet, entry);
            Assert.AreEqual("ru", result.Requested);
            Assert.IsTrue(result.Fallback);
            Assert.AreEqual("probe", result.Winner.Provider);
            Assert.AreEqual("main/en", result.Winner.Address);
            Assert.AreEqual(EntryDiagnostics.State.Missing, result.Steps.First().Status);
            StringAssert.Contains("AcquireSetAsync", EntryDiagnostics.Live(runtime, config.MainChannelId, otherId, other).Problem);
            Assert.AreEqual(owners, provider.Active);
            Assert.AreEqual(loads, provider.Loads.Count);
            var acquire = runtime.AcquireSetAsync(null, otherId);
            yield return Done(acquire);
            registrations.Add(acquire.Result);
            Assert.AreEqual("optional/ru", EntryDiagnostics.Live(runtime, config.MainChannelId, otherId, other).Winner.Address);
            Assert.AreEqual("main/en", EntryDiagnostics.Live(runtime, config.MainChannelId, mainSet, entry).Winner.Address);
            yield return Done(acquire.Result.ReleaseAsync());
            provider.Failure = "main/fr";
            yield return Done(runtime.SwitchLanguageAsync("fr"), false);
            result = EntryDiagnostics.Live(runtime, config.MainChannelId, mainSet, entry);
            StringAssert.Contains("injected source failure", result.PreviousFailure);
            StringAssert.Contains("probe:main/fr", result.PreviousFailure);
            Assert.AreEqual("ru", result.Requested);
            Assert.AreEqual("en", result.Winner.Language);
            config.Sets[0].RenameEntry(entry.Id, "unpublished");
            StringAssert.Contains("different", EntryDiagnostics.Live(runtime, config.MainChannelId, mainSet, entry).Problem);
        }

        [UnityTest] public IEnumerator DiagnosticsUsesTheSameTypedAssetFallbackAsTheRuntime()
        {
            config = LocalizationProjectConfig.Create(new[] { "en", "ru" });
            var set = config.Sets[0];
            var entry = set.AddEntry("icon", LocalizationEntryKind.Asset);
            var tables = new TableProbe();
            foreach (string language in new[] { "ru", "en" })
            {
                set.SetSources(language, new LocalizationSourceReference("tables", language, LocalizationSourceKind.AssetTable));
                tables.Data.Add(language, LocalizationSourceData.FromAssets(new Dictionary<string, UnityEngine.Object>
                    { ["icon"] = language == "en" ? (UnityEngine.Object)config : Texture2D.whiteTexture }));
            }
            var runtime = CreateTableRuntime(tables);
            yield return Done(runtime.InitializeAsync("ru"));
            var result = EntryDiagnostics.Live(runtime, config.MainChannelId, set.Id, entry, typeof(LocalizationProjectConfig));
            Assert.AreEqual(EntryDiagnostics.State.WrongType, result.Steps.First().Status);
            Assert.IsTrue(runtime.GetChannel().TryGetAsset<LocalizationProjectConfig>("icon", out var value));
            Assert.AreEqual(value.Language, result.Winner.Language);
            Assert.AreEqual("ru", EntryDiagnostics.Live(runtime, config.MainChannelId, set.Id, entry).Winner.Language);
            Assert.IsNull(EntryDiagnostics.Live(runtime, config.MainChannelId, set.Id, entry, typeof(Sprite)).Winner);
            Assert.AreEqual(2, tables.Requests.Count);
        }

        [UnityTest] public IEnumerator OptionalSetsLoadOnAcquireAndLastReleaseRequiresNoIO()
        {
            Create(); string set = AddOptionalSet(); var runtime = CreateRuntime(); yield return Done(runtime.InitializeAsync());
            Assert.That(provider.Loads.Any(p => p.StartsWith("optional/")), Is.False);
            var first = runtime.AcquireSetAsync(null, set); yield return Done(first); registrations.Add(first.Result);
            int loads = provider.Loads.Count; var second = runtime.AcquireSetAsync(null, set); yield return Done(second); registrations.Add(second.Result);
            Assert.That(Text(runtime, set: set), Is.EqualTo("optional/en")); Assert.That(provider.Loads.Count, Is.EqualTo(loads));
            yield return Done(first.Result.ReleaseAsync()); Assert.That(runtime.GetChannel().ActiveSetIds, Does.Contain(set));
            yield return Done(second.Result.ReleaseAsync()); Assert.That(runtime.GetChannel().ActiveSetIds, Does.Not.Contain(set)); Assert.That(provider.Loads.Count, Is.EqualTo(loads));
        }
        [UnityTest] public IEnumerator OptionalSetChangesReusePreparedTextButLanguageSwitchIsIsolated()
        {
            Create(); string optional = AddOptionalSet(); var runtime = CreateRuntime();
            yield return Done(runtime.InitializeAsync());
            var original = runtime.GetChannel().Retain(); retained.Add(original);
            var english = original.Snapshot.Sets[mainSet].Text;
            var acquire = runtime.AcquireSetAsync(null, optional); yield return Done(acquire); registrations.Add(acquire.Result);
            Assert.That(runtime.GetChannel().Sets[mainSet].Text, Is.SameAs(english));
            Assert.That(original.Snapshot.ActiveSetIds, Does.Not.Contain(optional));
            yield return Done(acquire.Result.ReleaseAsync());
            Assert.That(runtime.GetChannel().Sets[mainSet].Text, Is.SameAs(english));
            yield return Done(runtime.SwitchLanguageAsync("ru"));
            Assert.That(Text(runtime), Is.EqualTo("main/ru"));
            Assert.That(original.Snapshot.TryGetText("key", out var value), Is.True);
            Assert.That(value.Text, Is.EqualTo("main/en"));
        }

        [UnityTest] public IEnumerator SetChangesSerializeWithLanguagePreparation()
        {
            Create(); string set = AddOptionalSet(); var runtime = CreateRuntime(); yield return Done(runtime.InitializeAsync());
            provider.Delay = "main/ru"; var switching = runtime.SwitchLanguageAsync("ru"); var acquiring = runtime.AcquireSetAsync(null, set);
            Assert.That(acquiring.IsCompleted, Is.False); provider.Complete(); yield return Done(switching); yield return Done(acquiring); registrations.Add(acquiring.Result);
            Assert.That(Text(runtime, set: set), Is.EqualTo("optional/ru"));
            provider.Delay = "main/fr"; var next = runtime.SwitchLanguageAsync("fr"); var closing = acquiring.Result.ReleaseAsync();
            Assert.That(closing.IsCompleted, Is.False); provider.Complete(); yield return Done(next); yield return Done(closing);
            Assert.That(runtime.GetChannel().ActiveSetIds, Does.Not.Contain(set)); Assert.That(Text(runtime), Is.EqualTo("main/fr"));
        }
        [UnityTest] public IEnumerator FailedOptionalAcquireDoesNotRegisterOrDamageExistingState()
        {
            Create(); string set = AddOptionalSet(); var runtime = CreateRuntime(); yield return Done(runtime.InitializeAsync());
            var before = runtime.GetChannel(); int owners = provider.Active; provider.Failure = "optional/en";
            var failed = runtime.AcquireSetAsync(null, set); yield return Done(failed, false); _ = failed.Exception;
            Assert.That(runtime.GetChannel(), Is.SameAs(before)); Assert.That(provider.Active, Is.EqualTo(owners));
            provider.Failure = null; var retry = runtime.AcquireSetAsync(null, set); yield return Done(retry); registrations.Add(retry.Result);
        }
        [UnityTest] public IEnumerator UnsupportedLanguageDoesNotCancelAnAlreadyValidSwitch()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); provider.Delay = "main/ru";
            var switching = runtime.SwitchLanguageAsync("ru"); Assert.Throws<ArgumentException>(() => runtime.SwitchLanguageAsync("de"));
            provider.Complete(); yield return Done(switching); Assert.That(Text(runtime), Is.EqualTo("main/ru"));
        }
        [UnityTest] public IEnumerator BudgetsCoverTheEntireSetAcrossItsFallbackSources()
        {
            var runtime = Create(options: new LocalizationRuntimeOptions { MaxTextEntries = 2 }); yield return Done(runtime.InitializeAsync());
            var before = runtime.GetChannel(); var failed = runtime.SwitchLanguageAsync("ru"); yield return Done(failed, false);
            Assert.That(failed.Exception.ToString(), Does.Contain("limits")); Assert.That(runtime.GetChannel(), Is.SameAs(before));
        }
        [UnityTest] public IEnumerator ReloadUpdatesContentButKeepsDefinitionsFrozen()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); provider.Suffix = " updated";
            config.Sets[0].SetSources("en", new LocalizationSourceReference("probe", "unpublished", LocalizationSourceKind.TextTable));
            yield return Done(runtime.ReloadAsync()); Assert.That(Text(runtime), Is.EqualTo("main/en updated"));
        }

        [UnityTest] public IEnumerator IndependentChannelCanFinishWhileMainProviderIsStillPending()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync());
            provider.Delay = "voice/ru"; var main = runtime.SwitchLanguageAsync("ru");
            var other = runtime.SwitchLanguageAsync(independent, "ru"); yield return Done(other);
            Assert.That(main.IsCompleted, Is.False); Assert.That(Text(runtime), Is.EqualTo("main/en"));
            Assert.That(Text(runtime, independent), Is.EqualTo("main/ru")); provider.Complete(); yield return Done(main);
        }
        [UnityTest] public IEnumerator CancellationDuringInitializationDrainsAndAllowsRetry()
        {
            var runtime = Create(); provider.Delay = "main/en"; using var cancellation = new CancellationTokenSource();
            var initial = runtime.InitializeAsync(cancellationToken: cancellation.Token); cancellation.Cancel(); provider.Complete();
            yield return Done(initial, false); Assert.That(initial.IsCanceled, Is.True); Assert.That(runtime.IsInitialized, Is.False); Assert.That(provider.Active, Is.Zero);
            yield return Done(runtime.InitializeAsync());
        }
        [UnityTest] public IEnumerator QueuedAcquireCancellationDoesNotLeaveASetRegistered()
        {
            Create(); string set = AddOptionalSet(); var runtime = CreateRuntime(); yield return Done(runtime.InitializeAsync());
            provider.Delay = "main/ru"; var switching = runtime.SwitchLanguageAsync("ru");
            using var cancellation = new CancellationTokenSource(); var acquire = runtime.AcquireSetAsync(null, set, cancellation.Token);
            cancellation.Cancel(); yield return Done(acquire, false); Assert.That(acquire.IsCanceled, Is.True);
            provider.Complete(); yield return Done(switching);
            Assert.That(runtime.GetChannel().ActiveSetIds, Does.Not.Contain(set)); Assert.That(provider.Loads.Any(s => s.StartsWith("optional/")), Is.False);
        }
        [UnityTest] public IEnumerator EmptyChannelDoesNotLoadContentUntilASetIsAcquired()
        {
            Create(); config.MainChannel.SetStartup(mainSet, false); var runtime = CreateRuntime();
            yield return Done(runtime.InitializeAsync()); yield return Done(runtime.SwitchLanguageAsync("ru")); Assert.That(provider.Loads, Is.Empty);
            var acquire = runtime.AcquireSetAsync(null, mainSet); yield return Done(acquire); registrations.Add(acquire.Result);
            Assert.That(Text(runtime), Is.EqualTo("main/ru")); yield return Done(acquire.Result.ReleaseAsync()); Assert.That(provider.Active, Is.Zero);
        }
        [UnityTest] public IEnumerator PostCommitCleanupFailureIsReportedWithoutMisreportingSwitchFailure()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync()); int errors = 0;
            runtime.ObserverError += e => { Assert.That(e.ToString(), Does.Contain("cleanup probe")); errors++; };
            provider.FailNextCleanup = true; yield return Done(runtime.SwitchLanguageAsync("ru"));
            Assert.That(Text(runtime), Is.EqualTo("main/ru")); Assert.That(errors, Is.EqualTo(1));
        }
        [UnityTest] public IEnumerator ChannelWithNoSetBindingsHasAnEmptyReadableState()
        {
            Create(); var empty = config.AddChannel("Empty", new[] { "en" }); var runtime = CreateRuntime();
            yield return Done(runtime.InitializeAsync());
            Assert.That(runtime.GetChannel(empty.Id).TryGetText("key", out _), Is.False);
            Assert.That(runtime.GetChannel(empty.Id).TryGetAsset("key", out _), Is.False);
        }
        [UnityTest] public IEnumerator PreparationAndCleanupErrorsBothRemainObservable()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync()); var before = runtime.GetChannel();
            provider.Failure = "voice/ru"; provider.FailNextCleanup = true;
            var failed = runtime.SwitchLanguageAsync("ru"); yield return Done(failed, false);
            Assert.That(failed.Exception.ToString(), Does.Contain("injected source failure").And.Contain("cleanup probe"));
            Assert.That(runtime.GetChannel(), Is.SameAs(before));
        }
        [UnityTest] public IEnumerator SetReleasePreservesItsCleanupFailureForTheCaller()
        {
            Create(); string set = AddOptionalSet(); var runtime = CreateRuntime(); yield return Done(runtime.InitializeAsync());
            var acquire = runtime.AcquireSetAsync(null, set); yield return Done(acquire);
            provider.FailNextCleanup = true; var release = acquire.Result.ReleaseAsync(); yield return Done(release, false);
            Assert.That(release.Exception.ToString(), Does.Contain("cleanup probe")); Assert.That(acquire.Result.ReleaseAsync(), Is.SameAs(release));
            Assert.That(runtime.GetChannel().ActiveSetIds, Does.Not.Contain(set));
        }

        [UnityTest] public IEnumerator ProviderReplacementPreservesIndependentLanguagesAndActiveSets()
        {
            Create(true); string optional = AddOptionalSet(); var runtime = CreateRuntime();
            yield return Done(runtime.InitializeAsync());
            yield return Done(runtime.SwitchLanguageAsync(independent, "ru"));
            var acquire = runtime.AcquireSetAsync(null, optional); yield return Done(acquire); registrations.Add(acquire.Result);
            var next = new Probe { Suffix = " replacement" }; var registry = new LocalizationSourceRegistry(false); registry.Register("probe", next);
            yield return Done(runtime.ReplaceProvidersAsync(registry));
            Assert.That(runtime.GetChannel().RequestedLanguage, Is.EqualTo("en"));
            Assert.That(runtime.GetChannel(independent).RequestedLanguage, Is.EqualTo("ru"));
            Assert.That(runtime.GetChannel().ActiveSetIds, Does.Contain(optional));
            Assert.That(runtime.Get("key"), Is.EqualTo("main/en replacement"));
            Assert.That(provider.Active, Is.Zero);
            yield return Done(acquire.Result.ReleaseAsync());
            Assert.That(runtime.GetChannel().ActiveSetIds, Does.Not.Contain(optional));
            yield return Done(runtime.ReleaseAsync()); Assert.That(next.Active, Is.Zero);
        }
        [UnityTest] public IEnumerator FailedProviderReplacementPreservesRegistryForLaterReload()
        {
            var runtime = Create(true); yield return Done(runtime.InitializeAsync()); var before = runtime.GetChannel();
            var next = new Probe { Failure = "voice/en" }; var registry = new LocalizationSourceRegistry(false); registry.Register("probe", next);
            var failed = runtime.ReplaceProvidersAsync(registry); yield return Done(failed, false);
            Assert.That(failed.IsFaulted, Is.True); Assert.That(next.Active, Is.Zero);
            Assert.That(runtime.GetChannel(), Is.SameAs(before));
            provider.Suffix = " original"; yield return Done(runtime.ReloadAsync());
            Assert.That(runtime.Get("key"), Is.EqualTo("main/en original"));
        }
        [UnityTest] public IEnumerator CancelledProviderReplacementDrainsLateDataAndAllowsQueuedSwitch()
        {
            var runtime = Create(); yield return Done(runtime.InitializeAsync());
            var next = new Probe { Delay = "main/en" }; var registry = new LocalizationSourceRegistry(false); registry.Register("probe", next);
            using var cancel = new CancellationTokenSource();
            var replace = runtime.ReplaceProvidersAsync(registry, cancel.Token);
            var change = runtime.SwitchLanguageAsync("ru"); cancel.Cancel();
            Assert.That(change.IsCompleted, Is.False);
            next.Complete(); yield return Done(replace, false); yield return Done(change);
            Assert.That(replace.IsCanceled, Is.True); Assert.That(next.Active, Is.Zero);
            Assert.That(runtime.Get("key"), Is.EqualTo("main/ru"));
        }
        private sealed class Probe : ILocalizationSourceProvider
        {
            internal readonly List<string> Loads = new();
            internal int Active;
            internal string Failure, Delay, Suffix = "";
            internal bool FailNextCleanup;
            private TaskCompletionSource<LocalizationSourceLease> pending;
            private LocalizationSourceRequest delayed;
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token)
            {
                Loads.Add(request.Source.Address);
                if (request.Source.Address == Failure) return Task.FromException<LocalizationSourceLease>(new InvalidOperationException("injected source failure"));
                if (request.Source.Address == Delay) { delayed = request; pending = new(); return pending.Task; }
                return Task.FromResult(Data(request));
            }
            private LocalizationSourceLease Data(LocalizationSourceRequest request)
            {
                var entries = new Dictionary<string, string> { ["key"] = request.Source.Address + Suffix };
                if (request.Language == "en") entries.Add("fallback", "English fallback");
                Active++; return new(LocalizationSourceData.FromText(entries), () =>
                {
                    Active--;
                    if (FailNextCleanup) { FailNextCleanup = false; return Task.FromException(new InvalidOperationException("cleanup probe")); }
                    return Task.CompletedTask;
                });
            }
            internal void Complete() { var completion = pending; pending = null; Delay = null; completion.SetResult(Data(delayed)); }
        }
    }
}
