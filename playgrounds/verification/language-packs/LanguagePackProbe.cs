using System;
using System.IO;
using System.Linq;
using SimplyLocalize;
using UnityEngine;

public sealed class LanguagePackProbe : MonoBehaviour
{
    public string greetingId, voiceId;

    private async void Start()
    {
        try
        {
            string phase = Argument("-slCase");
            string runId = Guid.ParseExact(Argument("-slRun"), "N").ToString("N");
            Require(phase == "initial" || phase == "installed" || phase == "removed", "Unexpected test phase");
            Require(Application.companyName == "SLPack-" + runId && Application.productName == "Player-" + runId, "Wrong game identity");
            string folder = Path.GetFullPath(LocalizationLanguagePacks.DirectoryPath);
            Require(string.Equals(folder, Path.GetFullPath(Argument("-slFolder")), StringComparison.OrdinalIgnoreCase), "Wrong pack path: " + folder);
            bool installed = phase == "installed";
            var config = Resources.Load<LocalizationProjectConfig>(LocalizationProjectConfig.StartupResourcePath);
            Require(config && !config.AutoInitialize && config.EnableLanguagePacks, "Missing configuration");
            LocalizationLanguagePacks.EnsureDirectory(config);
            Require(Directory.GetFiles(folder).Length == (installed ? 2 : 0), "Unexpected pack files");
            try
            {
                var runtime = await Localization.InitializeAsync(config, "en", options: new LocalizationRuntimeOptions { PrepareAudio = false });
                Require(Localization.CurrentLanguage == "en", "Expected English at startup");
                Require(Localization.AvailableLanguages.SequenceEqual(installed ? new[] { "en", "pl" } : new[] { "en" }), "Unexpected languages");
                Require(config.MainChannel.Languages.SequenceEqual(new[] { "en" }), "Project definition changed");
                var reference = new LocalizationEntryReference(config.MainChannelId, greetingId);
                var voice = runtime.GetChannel(voiceId);
                var clip = runtime.GetAsset<AudioClip>("Spoken", voiceId);
                Require(clip && clip.name == "Line", "Missing original voice");
                Require(voice.TryGetText("Greeting", out var line) && line.Text == "Hello {0}", "Main override leaked into Voice");
                Require(!Localization.HasKey("OldGreeting"), "Obsolete key still present");
                CheckGreeting(installed ? "Welcome Ada" : "Hello Ada", installed ? "repair" : null);
                Require(Localization.Get("Settings") == (installed ? "Options" : "Settings"), "Unexpected Settings override");
                if (installed)
                {
                    Require(runtime.GetLanguageDisplayName("pl") == "Polski", "Missing language name");
                    await Localization.SetLanguageAsync("pl");
                    Require(Localization.CurrentLanguage == "pl", "Polish not selected");
                    CheckGreeting("Witaj Ada", "polish");
                    Require(runtime.GetChannel().TryGetText("Back", out var back) && back.Text == "Back" &&
                        back.RequestedLanguage == "pl" && back.Language == "en" && back.LanguagePackId == null, "Missing bundled fallback");
                    Require(runtime.GetChannel().TryGetText("Settings", out var settings) && settings.Text == "Options" &&
                        settings.Language == "en" && settings.LanguagePackId == "repair", "Missing override fallback");
                    Require(ReferenceEquals(voice, runtime.GetChannel(voiceId)) && voice.RequestedLanguage == "en" &&
                        runtime.GetAsset<AudioClip>("Spoken", voiceId) == clip, "Voice changed");
                    await Localization.SetLanguageAsync("en");
                    CheckGreeting("Welcome Ada", "repair");
                }

                void CheckGreeting(string expected, string pack)
                {
                    Require(runtime.TryGetText(reference, out var value) && value.LanguagePackId == pack &&
                        value.Language == Localization.CurrentLanguage, "Wrong translation by entry ID");
                    Require(runtime.Format(reference, new object[] { "Ada" }) == expected && Localization.Get("Greeting", "Ada") == expected,
                        "Wrong greeting, expected " + expected);
                }
            }
            finally { await Localization.ShutdownAsync(); }
            Debug.Log("PACK_PLAYER_PASS " + phase + " build=" + Application.buildGUID + " entry=" + greetingId + " path=" + folder);
            Application.Quit(0);
        }
        catch (Exception e)
        {
            Debug.LogError("PACK_PLAYER_FAIL " + e);
            Application.Quit(1);
        }
    }

    private static string Argument(string key) => Environment.GetCommandLineArgs().SkipWhile(s => s != key).Skip(1).First();
    private static void Require(bool ok, string error) { if (!ok) throw new InvalidOperationException(error); }
}
