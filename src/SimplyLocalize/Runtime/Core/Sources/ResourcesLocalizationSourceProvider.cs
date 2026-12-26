using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.Data;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SimplyLocalize
{
    /// <summary>Exact-address Resources loading. Tables bring their direct dependencies, even for one selected key.
    /// Cancellation waits for the native request to finish and cleans the late result before completing.</summary>
    public sealed class ResourcesLocalizationSourceProvider : ILocalizationSourceProvider, IBundledTableProvider
    {
        private readonly int thread = Environment.CurrentManagedThreadId;
        public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => kind switch
        {
            LocalizationSourceKind.TextTable => new(LocalizationLoadUnit.Table, false, false),
            LocalizationSourceKind.AssetTable => new(LocalizationLoadUnit.Table, true, false),
            LocalizationSourceKind.Appearance => new(LocalizationLoadUnit.Asset, true, false),
            _ => throw new NotSupportedException("Unknown Resources source kind.")
        };
        public async Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken cancellationToken)
        {
            if (thread != Environment.CurrentManagedThreadId || SynchronizationContext.Current == null)
                throw new InvalidOperationException("Resources loading requires the owning Unity thread and synchronization context.");
            if (request == null) throw new ArgumentNullException(nameof(request));
            GetCapabilities(request.Source.Kind);
            string address = request.Source.Address;
            if (!LocalizationResourceAddress.IsValid(address))
                throw new ArgumentException("Expected an exact relative Resources address.");
            if (request.Ownership == LocalizationResourceOwnership.Owned && !Application.isPlaying)
                throw new InvalidOperationException("Owned Resources loading is runtime-only; use Borrowed in EditMode.");
            if (request.SessionId != LocalizationResourceLease.Generation) throw new OperationCanceledException("Source request belongs to a previous play session.");
            cancellationToken.ThrowIfCancellationRequested();
            var native = new LocalizationResourceLease(request.Ownership == LocalizationResourceOwnership.Owned,
                request.OwnerId, request.OwnerName, request.RequestedLanguage);
            try
            {
                native.BeginRequest(address, request.Language);
                Object root;
                try
                {
                    var operation = Resources.LoadAsync<Object>(address);
                    if (!operation.isDone)
                    {
                        var completion = new TaskCompletionSource<bool>();
                        Action<AsyncOperation> finished = _ => completion.TrySetResult(true);
                        operation.completed += finished;
                        try { await completion.Task; }
                        finally { operation.completed -= finished; }
                    }
                    root = operation.asset;
                    native.TrackLoaded(address, request.Language, root);
                }
                finally { native.EndRequest(address); }
                cancellationToken.ThrowIfCancellationRequested();
                if (root == null) throw new InvalidOperationException("Missing localization resource: Resources/" + address);
                var data = await DecodeAsync(root, request, "Resources/" + address, cancellationToken);
                if (request.PrepareAudio)
                {
                    native.SetStage(LocalizationResourceStage.PreparingAudio);
                    await native.PrepareAudioAsync(request.AudioTimeoutSeconds, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                native.SetStage(LocalizationResourceStage.Ready);
                return new LocalizationSourceLease(data, native.ReleaseAsync);
            }
            catch (Exception error)
            {
                LocalizationResourceDiagnostics.Record(native, error is OperationCanceledException ? LocalizationResourceEventKind.Cancelled : LocalizationResourceEventKind.Failed, detail: error.Message);
                try { await native.ReleaseAsync(); }
                catch (Exception cleanup) { throw new AggregateException("Resources load and cleanup failed.", error, cleanup); }
                throw;
            }
        }
        // TextAsset.text, asset references and lease ownership stay on the Unity thread. Avoid a
        // thread-pool round trip (often a full frame) for small menus and on single-threaded WebGL.
        internal static Task<LocalizationSourceData> DecodeAsync(Object root, LocalizationSourceRequest request, string address, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Source.Kind != LocalizationSourceKind.TextTable || root is not TextAsset text)
                return Task.FromResult(Decode(root, request, address));
            string json = text.text;
#if !UNITY_WEBGL || UNITY_EDITOR
            if (json.Length >= 32768)
                return Task.Run(() => DecodeText(json, request, address, token), token);
#endif
            return Task.FromResult(DecodeText(json, request, address, token));
        }

        private static LocalizationSourceData DecodeText(string json, LocalizationSourceRequest request, string address, CancellationToken token)
        {
            if (json.Length > request.MaxSourceCharacters) throw Limit(address);
            Dictionary<string, string> parsed;
            try { parsed = LocalizationFileParser.Parse(json); }
            catch (Exception error) when (error is FormatException || error is OverflowException || error is ArgumentOutOfRangeException)
            { throw new FormatException("Invalid localization JSON at " + address + ": " + error.Message, error); }
            token.ThrowIfCancellationRequested();
            if (parsed.Count > request.MaxTextEntries) throw Limit(address);
            long total = 0, selected = 0;
            bool allSelected = true;
            foreach (var pair in parsed)
            {
                long size = (long)pair.Key.Length + (pair.Value?.Length ?? 0);
                total += size;
                if (total > request.MaxTextCharacters) throw Limit(address);
                if (request.IncludesKey(pair.Key)) selected += size;
                else allSelected = false;
            }
            // Most requests cover the entire table. Only allocate a subset for a real filter.
            var contents = allSelected ? parsed : parsed.Where(p => request.IncludesKey(p.Key))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            return LocalizationSourceData.TakeParsedText(contents, parsed.Count, selected);
        }

        internal static LocalizationSourceData Decode(Object root, LocalizationSourceRequest request, string address)
        {
            LocalizationSourceData data;
            switch (request.Source.Kind)
            {
                case LocalizationSourceKind.TextTable:
                    if (root is not TextAsset text) throw WrongType(address, "TextAsset");
                    data = DecodeText(text.text, request, address, default);
                    break;
                case LocalizationSourceKind.AssetTable:
                    if (root is not LocalizationAssetTable table) throw WrongType(address, "LocalizationAssetTable");
                    if (table.Count > request.MaxAssetEntries) throw Limit(address);
                    var assets = table.ReadValidated(address, request);
                    data = LocalizationSourceData.FromAssets(assets, table.Count);
                    break;
                case LocalizationSourceKind.Appearance:
                    if (root is not LocalizationAppearance appearance) throw WrongType(address, "LocalizationAppearance");
                    data = LocalizationSourceData.FromAppearance(appearance);
                    break;
                default: throw new NotSupportedException("Unknown source kind.");
            }
            return data;
        }
        private static Exception WrongType(string address, string type) => new InvalidOperationException(address + " is not a " + type + ".");
        private static Exception Limit(string address) => new InvalidOperationException("Localization source exceeds configured limits: " + address);
    }
}
