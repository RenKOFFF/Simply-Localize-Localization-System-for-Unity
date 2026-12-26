using System.Threading.Tasks;
#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
#endif

namespace SimplyLocalize
{
    public static partial class LocalizationLanguagePacks
    {
        /// <summary>On WebGL, wait for the browser to confirm persistence after Install or RemoveInstalled.
        /// Other platforms write directly to disk. Call from the Unity thread.</summary>
        public static Task FlushAsync()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return pendingFlush = FlushAfter(pendingFlush);
#else
            return Task.CompletedTask;
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern int SimplyLocalize_StartPackSync(string path);
        [DllImport("__Internal")] private static extern int SimplyLocalize_PackSyncStatus();
        [DllImport("__Internal")] private static extern int SimplyLocalize_PickPack(int limit);
        [DllImport("__Internal")] private static extern int SimplyLocalize_PackStatus();
        [DllImport("__Internal")] private static extern int SimplyLocalize_CopyPack([Out] byte[] target, int length);
        [DllImport("__Internal")] private static extern void SimplyLocalize_ClosePackPicker();

        private static Task pendingFlush = Task.CompletedTask;

        // A write can happen during another sync. Queue a separate confirmation for that write.
        private static async Task FlushAfter(Task previous)
        {
            try { await previous; }
            catch (Exception) { /* The previous caller receives its own error. Allow retries. */ }
            if (SimplyLocalize_StartPackSync(Application.persistentDataPath) == 0)
                throw new IOException("Browser storage is unavailable. The language pack change may not persist.");
            double deadline = Time.realtimeSinceStartupAsDouble + 30;
            int status;
            while ((status = SimplyLocalize_PackSyncStatus()) == 0)
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new TimeoutException("Timed out waiting for the browser to save language packs.");
                await Task.Yield();
            }
            if (status < 0) throw new IOException("The browser could not save language packs. Check site storage permissions and free space.");
        }

        internal static async Task<string> PickJsonAsync(Func<bool> cancelled)
        {
            // The browser needs the click gesture. Do not yield before opening the input.
            if (SimplyLocalize_PickPack(LanguagePackFile.MaxBytes) == 0)
                throw new InvalidOperationException("The browser file picker is unavailable or already open.");
            try
            {
                double deadline = Time.realtimeSinceStartupAsDouble + 300;
                int size;
                while ((size = SimplyLocalize_PackStatus()) == 0)
                {
                    if (cancelled()) return null;
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new TimeoutException("File selection timed out. Choose a language pack again.");
                    await Task.Yield();
                }
                if (cancelled() || size == -1) return null;
                if (size == -2) throw new FormatException("Choose a .slang.json file.");
                if (size == -3 || size > LanguagePackFile.MaxBytes) throw new FormatException("Language pack exceeds 2 MiB.");
                if (size == -4) throw new FormatException("The language pack must contain valid UTF-8 text.");
                if (size < 0) throw new IOException("Could not read the selected language pack.");
                var data = new byte[size];
                if (SimplyLocalize_CopyPack(data, data.Length) != data.Length)
                    throw new IOException("The selected file is no longer available.");
                return Utf8.GetString(data);
            }
            finally { SimplyLocalize_ClosePackPicker(); }
        }
#endif
    }
}
