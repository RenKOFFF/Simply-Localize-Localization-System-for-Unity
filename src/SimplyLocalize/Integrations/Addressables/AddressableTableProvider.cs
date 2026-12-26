using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

[assembly: UnityEngine.Scripting.AlwaysLinkAssembly]

namespace SimplyLocalize.Integrations
{
    public sealed class AddressableTableProvider : ILocalizationSourceProvider, IBundledTableProvider
    {
        public const string Id = LocalizationSourceReference.AddressablesProvider;

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Install()
        {
            LocalizationSourceRegistry.InstallOptionalProviders -= Register;
            LocalizationSourceRegistry.InstallOptionalProviders += Register;
        }

        private static void Register(LocalizationSourceRegistry registry) => registry.Register(Id, new AddressableTableProvider());

        public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind)
        {
            return kind switch
            {
                LocalizationSourceKind.TextTable => new(LocalizationLoadUnit.Table, false, false),
                LocalizationSourceKind.AssetTable => new(LocalizationLoadUnit.Table, true, false),
                LocalizationSourceKind.Appearance => new(LocalizationLoadUnit.Asset, true, false),
                _ => throw new NotSupportedException("Unknown Addressables source kind.")
            };
        }

        public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return request.Source.Kind switch
            {
                LocalizationSourceKind.TextTable => Load<TextAsset>(request, cancellationToken),
                LocalizationSourceKind.AssetTable => Load<LocalizationAssetTable>(request, cancellationToken),
                LocalizationSourceKind.Appearance => Load<LocalizationAppearance>(request, cancellationToken),
                _ => throw new NotSupportedException("Unknown Addressables source kind.")
            };
        }

        private static async Task<LocalizationSourceLease> Load<T>(LocalizationSourceRequest request, CancellationToken cancellationToken) where T : Object
        {
            cancellationToken.ThrowIfCancellationRequested();
            var handle = Addressables.LoadAssetAsync<T>(request.Source.LoadKey);
            try
            {
                if (!handle.IsDone)
                {
                    var ready = new TaskCompletionSource<bool>();
                    handle.Completed += _ => ready.TrySetResult(true);
                    await ready.Task;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null)
                    throw new InvalidOperationException("Could not load Addressables table: " + request.Source.Address, handle.OperationException);
                var data = await ResourcesLocalizationSourceProvider.DecodeAsync(handle.Result, request, "Addressables/" + request.Source.Address, cancellationToken);
                if (request.PrepareAudio && request.Source.Kind == LocalizationSourceKind.AssetTable)
                    await LocalizationResourceLease.PrepareAudioAsync(data.Assets.Values.OfType<AudioClip>().Distinct(), request.SessionId, request.AudioTimeoutSeconds, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return new LocalizationSourceLease(data, () =>
                {
                    if (handle.IsValid()) Addressables.Release(handle);
                    return Task.CompletedTask;
                });
            }
            catch
            {
                if (handle.IsValid()) Addressables.Release(handle);
                throw;
            }
        }
    }
}
