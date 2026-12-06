using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Editor.Data
{
    // Keep the access token in the editor. Only the renewable credential goes to the OS store.
    internal sealed class GoogleSheetsSession : ScriptableSingleton<GoogleSheetsSession>
    {
        [SerializeField] private GoogleSheetsGrant grant;
        [NonSerialized] private GoogleSheetsApi api;

        internal string StorageWarning { get; private set; }
#if UNITY_EDITOR_WIN
        [NonSerialized] private GoogleSheetsCredentialStore store;
        [NonSerialized] private bool loaded;
        private GoogleSheetsCredentialStore Store => store ??= new GoogleSheetsCredentialStore(Application.dataPath);

        [InitializeOnLoadMethod]
        private static void MigrateActiveSignIn()
        {
            EditorApplication.delayCall += () =>
            {
                if (instance.grant?.SignedIn == true) instance.EnsureLoaded();
            };
        }
#endif
        internal GoogleSheetsApi Current
        {
            get
            {
                EnsureLoaded();
                return grant?.SignedIn == true ? api ??= new GoogleSheetsApi(grant, credentialsChanged: PersistGrant) : null;
            }
        }

        private void EnsureLoaded()
        {
#if UNITY_EDITOR_WIN
            if (loaded) return;
            loaded = true;
            if (grant?.SignedIn == true) { PersistGrant(); return; }
            try { grant = Store.Load(); }
            catch (IOException e) { StorageWarning = e.Message; }
#endif
        }

        private void PersistGrant()
        {
#if UNITY_EDITOR_WIN
            try
            {
                if (grant?.CanRenew == true) Store.Save(grant);
                else Store.Delete();
                StorageWarning = grant?.SignedIn == true && !grant.CanRenew
                    ? "This sign-in lasts for this editor session. Reconnect to request renewable access." : null;
            }
            catch (IOException e) { StorageWarning = e.Message; }
#endif
        }

        internal void SignIn(GoogleSheetsGrant next)
        {
#if UNITY_EDITOR_WIN
            loaded = true;
#endif
            grant?.Clear();
            grant = next;
            api = null;
            PersistGrant();
        }

        internal void Disconnect()
        {
#if UNITY_EDITOR_WIN
            Store.Delete();
            loaded = true;
#endif
            grant?.Clear();
            grant = null;
            api = null;
            StorageWarning = null;
        }
    }

    [Serializable]
    internal sealed class GoogleSheetsGrant
    {
        [SerializeField] internal string AccessToken, RefreshToken, ClientId, ClientSecret;
        [SerializeField] internal long ExpiresAt;
        internal bool CanRenew => !string.IsNullOrEmpty(RefreshToken) && !string.IsNullOrEmpty(ClientId);
        internal bool SignedIn => !string.IsNullOrEmpty(AccessToken) || CanRenew;
        internal bool NeedsRefresh => CanRenew && (string.IsNullOrEmpty(AccessToken)
            || ExpiresAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= ExpiresAt - 60);

        internal void Clear()
        {
            AccessToken = RefreshToken = ClientId = ClientSecret = null;
            ExpiresAt = 0;
        }
    }
}
