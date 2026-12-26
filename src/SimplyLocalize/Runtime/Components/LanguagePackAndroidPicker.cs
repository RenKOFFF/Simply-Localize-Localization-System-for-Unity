#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;

namespace SimplyLocalize.Components
{
    [Preserve]
    internal sealed class LanguagePackAndroidPicker : AndroidJavaProxy
    {
        private const string Picker = "com.renkoff.simplylocalize.LanguagePackPicker";
        private static LanguagePackAndroidPicker active;
        private readonly TaskCompletionSource<string> result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private LanguagePackAndroidPicker() : base(Picker + "$Callback") { }

        internal static async Task<string> OpenAsync()
        {
            if (active != null) throw new InvalidOperationException("The file picker is already open.");
            active = new LanguagePackAndroidPicker();
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var picker = new AndroidJavaClass(Picker))
                    picker.CallStatic("open", activity, active, LanguagePackFile.MaxBytes);
                return await active.result.Task;
            }
            finally { active = null; }
        }

        // Called from Android's UI or document reader thread. Resume Unity work via await.
        [Preserve]
        public void complete(int status, string message)
        {
            if (status < 0) result.TrySetException(new InvalidOperationException(message));
            else result.TrySetResult(status == 0 ? null : message);
        }
    }
}
#endif
