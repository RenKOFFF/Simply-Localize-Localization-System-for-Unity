using System;
using UnityEngine;
using UnityEngine.Events;

namespace SimplyLocalize.Components
{
    /// <summary>Install a local text pack for the next initialization. No file access until requested.</summary>
    [AddComponentMenu("SimplyLocalize/Language Pack Importer")]
    public sealed class LanguagePackImporter : MonoBehaviour
    {
        [Tooltip("Optional. If empty, use the configuration of the initialized Localization facade.")]
        public LocalizationProjectConfig Config;
        [Tooltip("The language code after saving. Restart localization to use the installed pack.")]
        public UnityEvent<string> OnInstalled = new();
        [Tooltip("A validation, file selection or persistence error. Cancelling the picker sends no event.")]
        public UnityEvent<string> OnError = new();

        private bool importing;
        private LocalizationProjectConfig CurrentConfig =>
            Config ? Config : Localization.IsInitialized ? Localization.Config : null;

        /// <summary>Connect a Unity UI button directly to this method in a WebGL or Android Player.</summary>
        public void PickFile()
        {
#if (UNITY_WEBGL || UNITY_ANDROID) && !UNITY_EDITOR
            Import(null, true);
#else
            OnError?.Invoke("The file picker requires an Android or WebGL Player. On this platform use ImportJson.");
#endif
        }

        /// <summary>Accept JSON from an input field or a platform-specific picker.</summary>
        public void ImportJson(string json) => Import(json, false);

        private async void Import(string json, bool pick)
        {
            if (importing) { OnError?.Invoke("A language pack import is already in progress."); return; }
            importing = true;
            string language = null, error = null;
            try
            {
                var config = CurrentConfig;
                if (!config) throw new InvalidOperationException("Assign a configuration or initialize localization before importing.");
                if (!config.EnableLanguagePacks) throw new InvalidOperationException("Language packs are disabled for this project.");
#if (UNITY_WEBGL || UNITY_ANDROID) && !UNITY_EDITOR
                if (pick)
                {
#if UNITY_ANDROID
                    json = await LanguagePackAndroidPicker.OpenAsync();
#else
                    json = await LocalizationLanguagePacks.PickJsonAsync(() => !this);
#endif
                    if (!this || json == null) return;
                    if (!config || CurrentConfig != config)
                        throw new InvalidOperationException("The localization configuration changed. Choose the file again.");
                }
#endif
                language = await LocalizationLanguagePacks.InstallAsync(config, json);
            }
            catch (Exception e) { error = e.Message; }
            finally { importing = false; }
            if (!this) return;
            if (error == null) OnInstalled?.Invoke(language);
            else OnError?.Invoke(error);
        }
    }
}
