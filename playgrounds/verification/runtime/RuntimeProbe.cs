using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SimplyLocalize;
using SimplyLocalize.Components;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Profiling;
using UnityEngine.UI;

public sealed class RuntimeProbe : MonoBehaviour
{
    public LocalizationProjectConfig config;
    private const int Labels = 500;
    private int events, languageEvents, frames;
    private double previousFrame, longestFrame;
    private ProfilerRecorder gc;
    private long frameAllocations, peakUnityBytes;
    private Text label;
    private static double Now => Time.realtimeSinceStartupAsDouble * 1000;

    private void Update()
    {
        double now = Now;
        longestFrame = Math.Max(longestFrame, now - previousFrame);
        previousFrame = now;
        if (gc.Valid) frameAllocations += gc.LastValue;
        peakUnityBytes = Math.Max(peakUnityBytes, Profiler.GetTotalAllocatedMemoryLong());
        frames++;
    }

    private async void Start()
    {
        try
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
            if (Debug.isDebugBuild) gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            bool pack = Environment.GetCommandLineArgs().Contains("pack");
            config.EnableLanguagePacks = pack;
            if (pack)
            {
                var file = Path.Combine(LocalizationLanguagePacks.EnsureDirectory(config), "pl.slang.json");
                if (!File.Exists(file)) File.Copy(Path.Combine(Application.dataPath, "..", "..", "pl.slang.json"), file);
            }
            BuildUI();
            while (Localization.IsInitializing) await Task.Yield();
            for (int i = 0; i < 30; i++) await Task.Yield();
            Debug.Log($"RUNTIME_START {Application.unityVersion} GPU={SystemInfo.graphicsDeviceName} CPU={SystemInfo.processorType}");
            var options = new LocalizationRuntimeOptions { Ownership = LocalizationResourceOwnership.Owned };
            string chapter = config.Sets[1].Id;
            var main = config.MainChannelId;
            Task StartRuntime() => Localization.InitializeAsync(config, "en", options: options);
            await Measure("idle", async () => { for (int i = 0; i < 60; i++) await Task.Yield(); });
            await Measure("first", StartRuntime);
            CheckLanguage("en");
            await Localization.ShutdownAsync();
            await Measure("repeat", StartRuntime);
            CheckLanguage("en");
            var runtime = Localization.Runtime;
            LocalizationSetLease lease = null;
            for (int i = 0; i < 20; i++)
            {
                await Measure("enter", async () => lease = await runtime.AcquireSetAsync(main, chapter));
                CheckChapter("en");
                await Measure("leave", lease.ReleaseAsync);
                CheckReleased();
            }
            lease = await runtime.AcquireSetAsync(main, chapter);
            string other = pack ? "pl" : "de";
            for (int i = 0; i < 20; i++)
            {
                var language = i % 2 == 0 ? other : "en";
                await Measure("switch-" + language, () => Localization.SetLanguageAsync(language));
                CheckLanguage(language);
                CheckChapter(language == "pl" ? "en" : language);
            }
            await lease.ReleaseAsync();
            CheckReleased();
            await Measure("shutdown", Localization.ShutdownAsync);
            var final = LocalizationResourceDiagnostics.Capture();
            if (final.Resources.Count != 0 || final.Sets.Count != 0) throw new Exception("Leaked owners");
            if (Debug.isDebugBuild && (!gc.Valid || !sawAllocations)) throw new Exception("GC counter unavailable");
            Debug.Log("RUNTIME_PASS " + Application.buildGUID);
            Application.Quit(0);

            void CheckReleased()
            {
                if (runtime.GetAsset<AudioClip>("Voice", main, chapter) != null ||
                    LocalizationResourceDiagnostics.Capture().Resources.Count != 1) throw new Exception("Chapter still active");
            }
            void CheckChapter(string code)
            {
                var clip = runtime.GetAsset<AudioClip>("Voice", main, chapter);
                if (!clip || clip.name != "Voice-" + code || clip.loadState != AudioDataLoadState.Loaded ||
                    !runtime.GetAsset<Texture2D>("Poster", main, chapter)) throw new Exception("Missing chapter media");
            }
        }
        catch (Exception e) { Debug.LogException(e); Application.Quit(1); }
        finally { gc.Dispose(); }
    }

    private void CheckLanguage(string code)
    {
        if (label.text != code + " Line499" || Localization.Get("Line9999") != code + " Line9999" ||
            CountedLabel.Refreshes != Labels || events != 1 || languageEvents != 1)
            throw new Exception("Language update failed " + code);
    }

    private void BuildUI()
    {
        var canvas = new GameObject("Canvas", typeof(Canvas)).GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        for (int i = 0; i < Labels; i++)
        {
            label = new GameObject("Label", typeof(Text)).GetComponent<Text>();
            label.transform.SetParent(canvas.transform, false);
            label.rectTransform.sizeDelta = new Vector2(100, 14);
            label.rectTransform.anchoredPosition = new Vector2(i % 10 * 110 - 495, i / 10 * 14 - 343);
            label.font = font;
            label.fontSize = 11;
            label.gameObject.AddComponent<CountedLabel>().Key = "Line" + i;
        }
        var listener = gameObject.AddComponent<LocalizedEvent>();
        var callback = new UnityEvent();
        callback.AddListener(() => events++);
        typeof(LocalizedEvent).GetField("_fallbackEvent", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(listener, callback);
        Localization.OnLanguageChanged += _ => languageEvents++;
    }

    private bool sawAllocations;
    private async Task Measure(string phase, Func<Task> operation)
    {
        await Task.Yield();
        await Task.Yield();
        longestFrame = 0;
        frames = events = languageEvents = CountedLabel.Refreshes = 0;
        frameAllocations = 0;
        peakUnityBytes = Profiler.GetTotalAllocatedMemoryLong();
        double start = Now;
        await operation();
        double elapsed = Now - start;
        // A native async operation may finish before Unity drains its task queue that frame.
        int published = Time.frameCount;
        do { await Task.Yield(); } while (Time.frameCount == published);
        long allocated = gc.Valid ? frameAllocations : -1;
        sawAllocations |= allocated > 0;
        long heap = GC.GetTotalMemory(false), unity = Profiler.GetTotalAllocatedMemoryLong();
        int live = LocalizationResourceDiagnostics.Capture().Resources.Count;
        Debug.Log(FormattableString.Invariant($"SL_SAMPLE {phase},{elapsed:F3},{longestFrame:F3},{frames},{allocated},{heap},{unity},{CountedLabel.Refreshes},{events},{languageEvents},{live},{peakUnityBytes}"));
    }
}
