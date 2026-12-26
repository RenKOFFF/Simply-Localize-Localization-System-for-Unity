using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.TextProcessing;

namespace SimplyLocalize
{
    /// <summary>One player's localization state. Construct and use on the Unity thread.
    /// Main and FollowMain publish together; independent channels have independent operation gates.</summary>
    public sealed class LocalizationRuntime : IDisposable
    {
        private sealed class Group
        {
            internal readonly LocalizationGate Gate = new();
            internal CancellationTokenSource Switch;
            internal string[] Channels;
        }
        private readonly LocalizationRuntimeDefinition definition;
#if UNITY_EDITOR
        internal LocalizationRuntimeDefinition DiagnosticDefinition => definition;
        internal (string Channel, string Set, string Requested, string Message) LastSetFailure { get; private set; }
#endif
        private readonly PlayerSheetUpdates sheets;
        private readonly LanguagePackCatalog packs;
        private readonly Dictionary<string, string> languageNames;
        private LocalizationSourceRegistry sources;
        private CancellationTokenSource sourceChange;
        private readonly LocalizationRuntimeOptions options;
        private readonly bool ownsFormatter;
        private readonly Dictionary<string, Group> groups = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, int>> active = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LocalizationChannelLease> current = new(StringComparer.Ordinal);
        private readonly HashSet<Task> operations = new();
        private readonly CancellationTokenSource lifetime = new();
        private readonly int thread = Environment.CurrentManagedThreadId, session = LocalizationResourceLease.Generation;
        private readonly long ownerId = LocalizationResourceDiagnostics.NextId();
        private bool initializing, released;
        private Task release;
        public string MainChannelId => definition.MainId;
        public ReadOnlyCollection<string> ChannelIds { get; }
        public bool IsInitialized { get; private set; }
        public bool IsReleased => released;
        public ILocalizationTextFormatter Formatter { get; }
        /// <summary>All participants are committed before any subscriber runs. Subscriber failures do not roll back state.</summary>
        public event Action<LocalizationRuntime, IReadOnlyList<string>> Changed;
        // A set registration retains all other prepared sets. Their bindings only need a full channel
        // refresh for new content or when the first/last set brings in or removes shared appearances.
        internal event Action<LocalizationRuntime, IReadOnlyList<string>> ChannelsRefreshed;
        public event Action<Exception> ObserverError;
        /// <summary>Consumers detach their targets before source ownership is released. Do not start new work here.</summary>
        public event Action<LocalizationRuntime> Releasing;
        public IReadOnlyList<string> GetAvailableLanguages(string channelId = null) => Array.AsReadOnly(Channel(channelId).Languages);
        public IReadOnlyList<LocalizationLanguagePackInfo> LanguagePacks => packs?.Packs ?? Array.Empty<LocalizationLanguagePackInfo>();
        public IReadOnlyList<string> LanguagePackMessages => packs?.Messages ?? Array.Empty<string>();
        public string GetLanguageDisplayName(string language)
        {
            EnsureUsable();
            string code = LocalizationLanguageCode.Normalize(language);
            return languageNames.TryGetValue(code, out var name) ? name : code;
        }

        public LocalizationRuntime(LocalizationProjectConfig config, LocalizationSourceRegistry providers = null, LocalizationRuntimeOptions options = null,
            ILocalizationTextFormatter formatter = null)
            : this(config, providers, options, formatter, null, null) { }

        internal LocalizationRuntime(LocalizationProjectConfig config, LocalizationSourceRegistry providers, LocalizationRuntimeOptions options,
            ILocalizationTextFormatter formatter, Func<string, System.Diagnostics.Stopwatch, CancellationToken, Task<string>> fetchSheet, string sheetCache)
        {
            definition = new LocalizationRuntimeDefinition(config);
            sources = (providers ?? new LocalizationSourceRegistry()).Copy();
            this.options = (options ?? new LocalizationRuntimeOptions()).Copy();
            languageNames = config.Languages.ToDictionary(l => l.Code, l => l.DisplayName, StringComparer.Ordinal);
            if (config.EnableLanguagePacks) packs = new(config, definition.Index, options?.LanguagePackJson);
            if (config.SheetUpdates != SheetUpdateMode.Off && config.PlayerSheets?.Count > 0)
                sheets = new PlayerSheetUpdates(config, this.options, () => sources, fetchSheet, sheetCache);
            ownsFormatter = formatter == null;
            Formatter = formatter ?? new LocalizationMessageFormatter(this.options.MaxTemplates);
            ChannelIds = Array.AsReadOnly(definition.Channels.Keys.ToArray());
            var main = new Group { Channels = definition.Channels.Values.Where(c => c.Id == definition.MainId || c.Mode == LocalizationChannelMode.FollowMain).Select(c => c.Id).ToArray() };
            foreach (var channel in definition.Channels.Values)
            {
                groups.Add(channel.Id, main.Channels.Contains(channel.Id) ? main : new Group { Channels = new[] { channel.Id } });
                active.Add(channel.Id, channel.StartupSetIds.ToDictionary(id => id, _ => 1, StringComparer.Ordinal));
            }
        }
        public LocalizationChannelSnapshot GetChannel(string channelId = null)
        { RequireReady(); return current[Channel(channelId).Id].Snapshot; }
        public string Get(string key, params object[] args) => Format(key, args);
        public string Get(string key, Dictionary<string, object> namedArgs) => Format(key, namedArgs: namedArgs);
        /// <summary>Formats prepared content only. Missing keys are returned literally, without parsing them as templates.</summary>
        public string Format(string key, object[] args = null, Dictionary<string, object> namedArgs = null, string channelId = null, string setId = null)
        {
            RequireReady();
            return GetChannel(channelId).TryGetText(key, out var value, setId) ? Formatter.Format(value, args, namedArgs) : key ?? "";
        }
        public string Format(LocalizationEntryReference reference, object[] args = null, Dictionary<string, object> namedArgs = null)
        { return TryGetText(reference, out var value) ? Formatter.Format(value, args, namedArgs) : reference.EntryId ?? ""; }
        public T GetAsset<T>(string key, string channelId = null, string setId = null) where T : UnityEngine.Object =>
            GetChannel(channelId).TryGetAsset<T>(key, out var value, setId) ? (T)value.Asset : null;
        public bool TryGetText(LocalizationEntryReference reference, out LocalizationTextValue value)
        {
            RequireReady(); value = default;
            return definition.Index.Resolve(reference, out var entry) == LocalizationReferenceStatus.Found
                && entry.Kind == LocalizationEntryKind.Text && GetChannel(reference.ChannelId).TryGetText(entry.Key, out value, entry.SetId);
        }
        public bool TryGetAsset(LocalizationEntryReference reference, out LocalizationAssetValue value)
            => TryGetAsset<UnityEngine.Object>(reference, out value);
        public bool TryGetAsset<T>(LocalizationEntryReference reference, out LocalizationAssetValue value) where T : UnityEngine.Object
        {
            RequireReady(); value = default;
            return definition.Index.Resolve(reference, out var entry) == LocalizationReferenceStatus.Found
                && entry.Kind == LocalizationEntryKind.Asset && GetChannel(reference.ChannelId).TryGetAsset<T>(entry.Key, out value, entry.SetId);
        }
        public Task InitializeAsync(string mainLanguage = null, CancellationToken cancellationToken = default)
        {
            EnsureUsable();
            if (IsInitialized) return Task.CompletedTask;
            if (initializing) throw new InvalidOperationException("Initialization is already running. Await its task.");
            var main = definition.Channels[MainChannelId];
            string language = packs == null ? NormalizeSelection(main, mainLanguage)
                : LocalizationLanguageCode.Normalize(mainLanguage ?? main.DefaultLanguage);
            initializing = true;
            return RunTracked(async () =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
                var prepared = new Dictionary<string, LocalizationChannelLease>(StringComparer.Ordinal);
                Exception failure = null;
                try
                {
                    if (packs != null)
                    {
                        await packs.LoadAsync(main, languageNames, linked.Token);
                        Check(linked.Token);
                        if (!main.Languages.Contains(language))
                        {
                            packs.Warn("Language " + language + " is unavailable. Using " + main.DefaultLanguage + ".");
                            language = main.DefaultLanguage;
                        }
                    }
                    if (sheets != null) await sheets.Prepare((channel, set) => active[channel].ContainsKey(set), linked.Token);
                    foreach (var channel in definition.Channels.Values)
                    {
                        string requested = groups[channel.Id] == groups[MainChannelId] ? language : channel.DefaultLanguage;
                        prepared.Add(channel.Id, new LocalizationChannelLease(await Prepare(channel, requested, active[channel.Id].Keys, linked.Token)));
                    }
                    Check(linked.Token);
                    foreach (var pair in prepared) current.Add(pair.Key, pair.Value);
                    prepared.Clear(); IsInitialized = true;
                    sheets?.StartRefresh(lifetime.Token);
                    Notify(ChannelIds);
                }
                catch (Exception error) { failure = error; throw; }
                finally { try { await ReleaseOwners(prepared.Values, failure); } finally { initializing = false; } }
            });
        }
        public Task SwitchLanguageAsync(string language, CancellationToken cancellationToken = default) => SwitchLanguageAsync(MainChannelId, language, cancellationToken);
        public Task SwitchLanguageAsync(string channelId, string language, CancellationToken cancellationToken = default)
            => ChangeLanguageAsync(channelId, language, false, cancellationToken);
        private Task ChangeLanguageAsync(string channelId, string language, bool reload, CancellationToken cancellationToken)
        {
            RequireReady(); var channel = Channel(channelId);
            if (channel.Mode == LocalizationChannelMode.FollowMain) throw new InvalidOperationException("Switch Main to change a FollowMain channel.");
            language = NormalizeSelection(channel, language);
            var group = groups[channel.Id];
            var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            var previous = group.Switch; group.Switch = linked; Cancel(previous);
            return RunTracked(async () =>
            {
                bool entered = false;
                var prepared = new Dictionary<string, LocalizationChannelLease>(StringComparer.Ordinal);
                Exception failure = null;
                try
                {
                    await group.Gate.WaitAsync(linked.Token); entered = true; Check(linked.Token);
                    // Check under the gate: choosing the current language still cancels and drains an older switch.
                    if (!reload && current[channel.Id].Snapshot.RequestedLanguage == language) return;
                    foreach (string id in group.Channels)
                        prepared.Add(id, new LocalizationChannelLease(await Prepare(definition.Channels[id], language, active[id].Keys, linked.Token)));
                    Check(linked.Token);
                    var old = prepared.Keys.Select(id => current[id]).ToArray();
                    foreach (var pair in prepared) current[pair.Key] = pair.Value;
                    prepared.Clear(); Notify(Array.AsReadOnly(group.Channels));
                    await ReleaseAfterCommit(old);
                }
                catch (Exception error) { failure = error; throw; }
                finally
                {
                    try { await ReleaseOwners(prepared.Values, failure); }
                    finally
                    {
                        if (entered) group.Gate.Release();
                        if (ReferenceEquals(group.Switch, linked)) group.Switch = null;
                        linked.Dispose();
                    }
                }
            });
        }
        /// <summary>Reload source content using the frozen definitions. Recreate the runtime to adopt authoring changes.</summary>
        public Task ReloadAsync(string channelId = null, CancellationToken cancellationToken = default)
        {
            var channel = Channel(channelId);
            string leader = channel.Mode == LocalizationChannelMode.FollowMain ? MainChannelId : channel.Id;
            return ChangeLanguageAsync(leader, GetChannel(leader).RequestedLanguage, true, cancellationToken);
        }
        /// <summary>Replaces provider registrations and all active content atomically, preserving channel languages and set registrations.</summary>
        public Task ReplaceProvidersAsync(LocalizationSourceRegistry providers, CancellationToken cancellationToken = default)
        {
            RequireReady(); var replacement = (providers ?? throw new ArgumentNullException(nameof(providers))).Copy();
            var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            var previous = sourceChange; sourceChange = linked; Cancel(previous);
            var participants = groups.Values.Distinct().ToArray();
            foreach (var group in participants) Cancel(group.Switch);
            return RunTracked(async () =>
            {
                var acquired = new List<Group>();
                var prepared = new Dictionary<string, LocalizationChannelLease>(); Exception failure = null;
                try
                {
                    foreach (var group in participants) { await group.Gate.WaitAsync(linked.Token); acquired.Add(group); }
                    Check(linked.Token);
                    foreach (string id in ChannelIds)
                        prepared.Add(id, new LocalizationChannelLease(await Prepare(definition.Channels[id], current[id].Snapshot.RequestedLanguage,
                            active[id].Keys, linked.Token, replacement)));
                    Check(linked.Token); var old = current.Values.ToArray();
                    sources = replacement;
                    foreach (var pair in prepared) current[pair.Key] = pair.Value;
                    prepared.Clear(); Notify(ChannelIds); await ReleaseAfterCommit(old);
                }
                catch (Exception error) { failure = error; throw; }
                finally
                {
                    try { await ReleaseOwners(prepared.Values, failure); }
                    finally
                    {
                        foreach (var group in acquired) group.Gate.Release();
                        if (ReferenceEquals(sourceChange, linked)) sourceChange = null;
                        linked.Dispose();
                    }
                }
            });
        }
        internal string FindDemandSet(string channelId, string setId, string key, LocalizationEntryReference reference, LocalizationEntryKind kind)
        {
            if (!definition.Channels.TryGetValue(channelId, out var channel)) return null;
            if (reference.IsSet)
            {
                if (definition.Index.Resolve(reference, out var entry) != LocalizationReferenceStatus.Found || entry.Kind != kind) return null;
                setId = entry.SetId;
            }
            else
            {
                setId ??= channel.DefaultSetId;
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(setId) || !channel.SetIds.Contains(setId)
                    || !definition.Sets[setId].HasEntry(key, kind)) return null;
            }
            return channel.StartupSetIds.Contains(setId) ? null : setId;
        }

        public Task<LocalizationSetLease> AcquireSetAsync(string channelId, string setId, CancellationToken cancellationToken = default)
        {
            RequireReady(); var channel = Channel(channelId);
            if (!channel.SetIds.Contains(setId)) throw new ArgumentException("Set is not available to this channel.", nameof(setId));
            LocalizationSetLease result = null;
            var task = RunTracked(async () =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
                var group = groups[channel.Id]; await group.Gate.WaitAsync(linked.Token);
                try
                {
                    Check(linked.Token);
                    if (active[channel.Id].TryGetValue(setId, out int count)) active[channel.Id][setId] = count + 1;
                    else
                    {
                        var before = current[channel.Id];
                        var candidate = await Extend(channel, before.Snapshot, setId, linked.Token);
                        try { Check(linked.Token); }
                        catch { await candidate.ReleaseOwner(); throw; }
                        active[channel.Id].Add(setId, 1); current[channel.Id] = new(candidate);
                        sheets?.StartRefresh(lifetime.Token);
                        NotifySet(channel.Id, before.Snapshot); await ReleaseAfterCommit(new[] { before });
                    }
                    result = new LocalizationSetLease(() => ReleaseSet(channel.Id, setId));
                }
                finally { group.Gate.Release(); }
            });
            return Result();
            async Task<LocalizationSetLease> Result() { await task; return result; }
        }
        private Task ReleaseSet(string channelId, string setId)
        {
            EnsureThread();
            if (released || session != LocalizationResourceLease.Generation) return Task.CompletedTask;
            return RunTracked(async () =>
            {
                var group = groups[channelId];
                try { await group.Gate.WaitAsync(lifetime.Token); }
                catch (OperationCanceledException) when (released) { return; }
                try
                {
                    if (released) return;
                    if (--active[channelId][setId] > 0) return;
                    active[channelId].Remove(setId);
                    var before = current[channelId]; var state = before.Snapshot;
                    var retained = state.Sets.Where(p => p.Key != setId).ToDictionary(p => p.Key, p => p.Value.Retain(), StringComparer.Ordinal);
                    var appearances = retained.Count == 0 ? new Dictionary<string, LocalizationSourceLease>() : state.Appearances.ToDictionary(p => p.Key, p => p.Value.Retain(), StringComparer.Ordinal);
                    current[channelId] = new(new LocalizationChannelSnapshot(channelId, state.RequestedLanguage, state.ResolvedLanguage, state.DefaultSetId, retained, appearances));
                    NotifySet(channelId, state); await ReleaseOwners(new[] { before });
                }
                finally { group.Gate.Release(); }
            });
        }
        private async Task<LocalizationChannelSnapshot> Extend(LocalizationRuntimeDefinition.Channel channel, LocalizationChannelSnapshot before, string setId, CancellationToken token)
        {
            var sets = before.Sets.ToDictionary(p => p.Key, p => p.Value.Retain(), StringComparer.Ordinal);
            var appearances = before.Appearances.ToDictionary(p => p.Key, p => p.Value.Retain(), StringComparer.Ordinal);
            try
            {
                string[] chain = channel.Chain(before.RequestedLanguage);
                if (sheets != null) await sheets.Prepare((c, s) => c == channel.Id && s == setId, token);
                sets.Add(setId, await PrepareSet(channel, definition.Sets[setId], before.RequestedLanguage, chain, token));
                if (before.Sets.Count == 0) await PrepareAppearances(channel, before.RequestedLanguage, chain, appearances, token);
                return new(channel.Id, before.RequestedLanguage, chain[0], channel.DefaultSetId, sets, appearances);
            }
            catch (Exception error)
            {
                try { await LocalizationChannelSnapshot.ReleaseSources(sets.Values.SelectMany(s => s.Sources).Concat(appearances.Values)); }
                catch (Exception cleanup) { throw new AggregateException("Channel preparation and cleanup failed.", error, cleanup); }
                throw;
            }
        }
        private async Task<LocalizationChannelSnapshot> Prepare(LocalizationRuntimeDefinition.Channel channel, string requested, IEnumerable<string> setIds, CancellationToken token,
            LocalizationSourceRegistry providers = null)
        {
            var sets = new Dictionary<string, LocalizationPreparedSet>(StringComparer.Ordinal);
            var appearances = new Dictionary<string, LocalizationSourceLease>(StringComparer.Ordinal);
            try
            {
                string[] chain = channel.Chain(requested);
                foreach (string id in setIds) sets.Add(id, await PrepareSet(channel, definition.Sets[id], requested, chain, token, providers));
                if (sets.Count != 0) await PrepareAppearances(channel, requested, chain, appearances, token, providers);
                return new(channel.Id, requested, chain[0], channel.DefaultSetId, sets, appearances);
            }
            catch (Exception error)
            {
                try { await LocalizationChannelSnapshot.ReleaseSources(sets.Values.SelectMany(s => s.Sources).Concat(appearances.Values)); }
                catch (Exception cleanup) { throw new AggregateException("Channel preparation and cleanup failed.", error, cleanup); }
                throw;
            }
        }
        private async Task<LocalizationPreparedSet> PrepareSet(LocalizationRuntimeDefinition.Channel channel, LocalizationRuntimeDefinition.Set set, string requested, string[] chain, CancellationToken token,
            LocalizationSourceRegistry providers = null)
        {
            var result = new LocalizationPreparedSet();
            var updates = sheets?.ForSet(channel.Id, set.Id, requested);
            long textEntries = 0, assetEntries = 0, textCharacters = 0;
            var registry = providers ?? sources;
            var requests = new List<LocalizationSourceRequest>();
#if UNITY_EDITOR
            result.Requests = requests;
            int loading = -1;
#endif
            foreach (string language in chain)
            {
                if (!set.Sources.TryGetValue(language, out var descriptors)) continue;
                foreach (var source in descriptors)
                {
                    var keys = source.Kind == LocalizationSourceKind.TextTable ? set.TextKeys : set.AssetKeys;
                    if (keys.Count > 0) requests.Add(Request(channel, source, language, requested, keys));
                }
            }

            try
            {
                HashSet<string> seen = null;
                string previous = null;
                for (int i = 0; i < requests.Count; i++)
                {
                    var request = requests[i];
                    var source = request.Source;
                    string language = request.Language;
                    if (result.Sources.Count == i)
                    {
#if UNITY_EDITOR
                        loading = i;
#endif
                        if (i + 1 < requests.Count && registry.CanPairText(source) && registry.CanPairText(requests[i + 1].Source))
                            await LoadTextPair(registry, request, requests[i + 1], result.Sources, token);
                        else result.Sources.Add(await registry.LoadAsync(request, token));
#if UNITY_EDITOR
                        loading = -1;
#endif
                    }
                    var lease = result.Sources[i];
                    var data = lease.Data;
                    if (source.Kind == LocalizationSourceKind.TextTable) textEntries += data.SourceEntryCount;
                    else assetEntries += data.SourceEntryCount;
                    textCharacters += data.TextCharacters;
                    if (textEntries > options.MaxTextEntries || assetEntries > options.MaxAssetEntries || textCharacters > options.MaxTextCharacters)
                        throw new InvalidOperationException("Content set exceeds configured limits: " + set.Id);
                    if (updates != null && source.Kind == LocalizationSourceKind.TextTable)
                        updates.AddSource(language, source, data.Text);

                    // Each individual table already guarantees unique keys.
                    bool checkDuplicates = set.Sources[language].Length > 1;
                    if (checkDuplicates && previous != language) (seen ??= new HashSet<string>(StringComparer.Ordinal)).Clear();
                    previous = language;
                    if (result.Text.Count == 0 && data.Text.Count > 0)
                        result.Text.EnsureCapacity(Math.Min(set.TextKeys.Count, data.Text.Count));
                    foreach (var pair in data.Text)
                    {
                        if (!set.TextKeys.Includes(pair.Key)) continue;
                        if (checkDuplicates && !seen.Add(pair.Key)) throw DuplicateKey(pair.Key, channel.Name, set.Id, requests, result.Sources, i);
                        if (!string.IsNullOrEmpty(pair.Value)) result.Text.TryAdd(pair.Key, new(pair.Value, language, requested));
                    }
                    foreach (var pair in data.Assets)
                    {
                        if (!set.AssetKeys.Includes(pair.Key)) continue;
                        if (checkDuplicates && !seen.Add(pair.Key)) throw DuplicateKey(pair.Key, channel.Name, set.Id, requests, result.Sources, i);
                        if (pair.Value != null)
                        {
                            if (!result.Assets.TryGetValue(pair.Key, out var candidates)) result.Assets.Add(pair.Key, candidates = new());
                            candidates.Add(new(pair.Value, language, requested, lease));
                        }
                    }
                }
                if (updates != null)
                    (textEntries, textCharacters) = await updates.ApplyAsync(result.Text, textEntries, textCharacters, token);
                if (channel.Id == MainChannelId) packs?.Apply(set.Id, chain, requested, result.Text, options, textEntries, textCharacters);
                return result;
            }
            catch (Exception error)
            {
#if UNITY_EDITOR
                if (!(error is OperationCanceledException) && !token.IsCancellationRequested)
                {
                    string message = error.Message;
                    if (loading >= 0)
                    {
                        // Paired loads are one operation. Report both addresses without
                        // attributing an exception to the wrong member of the pair.
                        string Route(int n) => requests[n].Source.ProviderId + ":" + requests[n].Source.Address;
                        bool pair = loading + 1 < requests.Count && registry.CanPairText(requests[loading].Source)
                            && registry.CanPairText(requests[loading + 1].Source);
                        message = Route(loading) + (pair ? " + " + Route(loading + 1) : "") + " — " + message;
                    }
                    LastSetFailure = (channel.Id, set.Id, requested, message);
                }
#endif
                try { await LocalizationChannelSnapshot.ReleaseSources(result.Sources); }
                catch (Exception cleanup) { throw new AggregateException("Set preparation and cleanup failed.", error, cleanup); }
                throw;
            }
        }
        private static InvalidOperationException DuplicateKey(string key, string channel, string set,
            List<LocalizationSourceRequest> requests, List<LocalizationSourceLease> sources, int current)
        {
            // Search only on failure. The common path keeps the existing key set.
            var request = requests[current];
            string Describe(int index) => requests[index].Source.ProviderId + ":" + requests[index].Source.Address;
            string first = null;
            for (int i = 0; i < current; i++)
            {
                if (requests[i].Language != request.Language) continue;
                var data = sources[i].Data;
                if (data.Text.ContainsKey(key) || data.Assets.ContainsKey(key)) { first = Describe(i); break; }
            }
            return new InvalidOperationException($"Multiple sources define the same key in one set/language: {key} " +
                $"({channel} / {set} / {request.Language}) — {first} and {Describe(current)}.");
        }

        // Start on Unity's thread, overlap at most two built-in text tables, merge in declaration
        // order. Wait even after a failure so preparation cleanup can release every late success.
        private static async Task LoadTextPair(LocalizationSourceRegistry registry, LocalizationSourceRequest first,
            LocalizationSourceRequest second, List<LocalizationSourceLease> owners, CancellationToken token)
        {
            var a = registry.LoadAsync(first, token);
            var b = registry.LoadAsync(second, token);
            try { await Task.WhenAll(a, b); }
            finally
            {
                if (a.IsCompletedSuccessfully) owners.Add(a.Result);
                if (b.IsCompletedSuccessfully) owners.Add(b.Result);
            }
        }

        private async Task PrepareAppearances(LocalizationRuntimeDefinition.Channel channel, string requested, string[] chain, Dictionary<string, LocalizationSourceLease> target, CancellationToken token,
            LocalizationSourceRegistry providers = null)
        {
            foreach (string language in chain)
                if (definition.Appearances.TryGetValue(language, out var source)) target.Add(language, await (providers ?? sources).LoadAsync(Request(channel, source, language, requested, null), token));
            if (channel.Id == MainChannelId && packs?.IsAddition(chain[0]) == true)
                foreach (string fallback in chain)
                    if (target.TryGetValue(fallback, out var appearance))
                    { target.Add(chain[0], appearance.Retain()); break; }
        }
        private LocalizationSourceRequest Request(LocalizationRuntimeDefinition.Channel channel, LocalizationSourceReference source, string language, string requested, LocalizationSourceKeys keys) =>
            new(source, language, keys, options, ownerId, (options.DiagnosticName ?? "Localization runtime") + "/" + channel.Name, requested);
        private LocalizationRuntimeDefinition.Channel Channel(string id)
        { EnsureUsable(); return definition.Channels.TryGetValue(id ?? MainChannelId, out var channel) ? channel : throw new ArgumentException("Unknown channel identity.", nameof(id)); }
        private static string NormalizeSelection(LocalizationRuntimeDefinition.Channel channel, string language)
        {
            string code = LocalizationLanguageCode.Normalize(language ?? channel.DefaultLanguage);
            return channel.Languages.Contains(code) ? code : throw new ArgumentException("Language is not available to channel " + channel.Name + ": " + code, nameof(language));
        }
        private void NotifySet(string channelId, LocalizationChannelSnapshot before)
        {
            bool appearanceChanged = before.Appearances.Count != current[channelId].Snapshot.Appearances.Count;
            if (Changed != null || (appearanceChanged && ChannelsRefreshed != null))
                Notify(Array.AsReadOnly(new[] { channelId }), appearanceChanged);
        }
        private void Notify(IReadOnlyList<string> channels, bool refreshBindings = true)
        {
            var observers = Changed;
            if (refreshBindings) Dispatch(ChannelsRefreshed, channels);
            Dispatch(observers, channels);
        }
        private void Dispatch(Action<LocalizationRuntime, IReadOnlyList<string>> handlers, IReadOnlyList<string> channels)
        {
            foreach (Action<LocalizationRuntime, IReadOnlyList<string>> subscriber in handlers?.GetInvocationList() ?? Array.Empty<Delegate>())
                try { subscriber(this, channels); } catch (Exception error) { Report(error); }
        }
        private void Report(Exception error)
        {
            if (ObserverError == null) { UnityEngine.Debug.LogException(error); return; }
            foreach (Action<Exception> observer in ObserverError.GetInvocationList())
                try { observer(error); } catch (Exception nested) { UnityEngine.Debug.LogException(nested); }
        }
        private async Task ReleaseAfterCommit(IEnumerable<LocalizationChannelLease> old)
        { try { await ReleaseOwners(old); } catch (Exception error) { Report(error); } }
        private static async Task ReleaseOwners(IEnumerable<LocalizationChannelLease> owners, Exception preparationError = null)
        {
            List<Exception> errors = null;
            foreach (var owner in owners) try { await owner.ReleaseAsync(); } catch (Exception error) { (errors ??= new()).Add(error); }
            if (errors != null)
            {
                if (preparationError != null) errors.Insert(0, preparationError);
                throw new AggregateException(errors);
            }
        }
        private Task RunTracked(Func<Task> action)
        {
            var completion = new TaskCompletionSource<bool>(); operations.Add(completion.Task);
            Run(); return completion.Task;
            async void Run()
            {
                try { await action(); operations.Remove(completion.Task); completion.TrySetResult(true); }
                catch (OperationCanceledException) { operations.Remove(completion.Task); completion.TrySetCanceled(); }
                catch (Exception error) { operations.Remove(completion.Task); completion.TrySetException(error); }
            }
        }
        public Task ReleaseAsync()
        {
            EnsureThread(); if (release != null) return release;
            var completion = new TaskCompletionSource<bool>(); release = completion.Task; released = true;
            foreach (Action<LocalizationRuntime> subscriber in Releasing?.GetInvocationList() ?? Array.Empty<Delegate>())
                try { subscriber(this); } catch (Exception error) { Report(error); }
            Releasing = null;
            Cancel(lifetime); Finish(); return release;
            async void Finish()
            {
                Exception failure = null;
                try
                {
                    try { await Task.WhenAll(operations.ToArray()); } catch { /* Each operation keeps its own failure. */ }
                    if (sheets != null) await sheets.Drain();
                    var owners = current.Values.ToArray(); current.Clear(); IsInitialized = false;
                    Changed = null; ChannelsRefreshed = null;
                    await ReleaseOwners(owners);
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    if (ownsFormatter) ((LocalizationMessageFormatter)Formatter).ClearCache();
                    ObserverError = null;
                    lifetime.Dispose();
                }
                if (failure == null) completion.TrySetResult(true); else completion.TrySetException(failure);
            }
        }
        public void Dispose() => LocalizationChannelLease.Observe(ReleaseAsync());
        private void EnsureThread()
        { if (thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Use the runtime on its owning Unity thread."); }
        private void EnsureUsable()
        {
            EnsureThread(); if (released) throw new ObjectDisposedException(nameof(LocalizationRuntime));
            if (session != LocalizationResourceLease.Generation) throw new OperationCanceledException("Runtime belongs to a previous play session.");
        }
        private void RequireReady() { EnsureUsable(); if (!IsInitialized) throw new InvalidOperationException("Await InitializeAsync before using channel state."); }
        private void Check(CancellationToken token) { token.ThrowIfCancellationRequested(); EnsureUsable(); }
        private void Cancel(CancellationTokenSource source)
        { if (source != null) try { source.Cancel(); } catch (Exception error) { Report(error); } }
    }

    /// <summary>One active-set registration. Startup registrations remain active until runtime release.</summary>
    public sealed class LocalizationSetLease : IDisposable
    {
        private readonly int thread = Environment.CurrentManagedThreadId;
        private Func<Task> cleanup;
        private Task release;
        internal LocalizationSetLease(Func<Task> cleanup) => this.cleanup = cleanup;
        public Task ReleaseAsync()
        {
            if (thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Release set owners on their owning Unity thread.");
            if (release != null) return release;
            var completion = new TaskCompletionSource<bool>(); release = completion.Task;
            Finish(); return release;
            async void Finish()
            {
                try { var action = cleanup; cleanup = null; await action(); completion.TrySetResult(true); }
                catch (Exception error) { completion.TrySetException(error); }
            }
        }
        public void Dispose() => LocalizationChannelLease.Observe(ReleaseAsync());
    }
}
