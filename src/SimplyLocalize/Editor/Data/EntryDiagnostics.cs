using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Editor.Data
{
    // Reports contain strings only. They never hold a lease, table or game asset across a switch.
    internal sealed class EntryDiagnostics
    {
        internal enum State { NoTable, NoTranslation, TextOnly, Missing, Empty, Unassigned, WrongType, Available, Error }
        internal sealed class Step
        {
            internal string Language, Provider, Address, Path, Note, Preview;
            internal State Status;
        }

        internal readonly List<Step> Steps = new();
        internal string Requested, PreviousFailure, Problem;
        internal Step Winner;
        internal bool Fallback => Winner != null && Winner.Language != Requested;

        internal static EntryDiagnostics Saved(LocalizationChannelDefinition channel, LocalizationContentSet set,
            LocalizationEntryDefinition entry, string language, Type expected = null)
        {
            if (!channel.SetIds.Contains(set.Id) || !channel.Languages.Contains(language))
                throw new InvalidOperationException("Select an available set and language.");
            var report = new EntryDiagnostics { Requested = language };
            LocalizationEditorReaders.ResetResources();
            var kind = Kind(entry);
            foreach (string code in new LocalizationRuntimeDefinition.Channel(channel).Chain(language))
            {
                var sources = set.Sources.FirstOrDefault(b => b.Language == code)?.Sources;
                int start = report.Steps.Count;
                Step owner = null;
                if (sources != null)
                foreach (var source in sources.Where(s => s.Kind == kind))
                {
                    var step = report.Add(code, source, resolvePath: false);
                    try
                    {
                        if (kind == LocalizationSourceKind.TextTable)
                        {
                            var table = LocalizationEditorReaders.ReadText(source.Copy());
                            step.Path = table.AssetPath;
                            InspectText(step, table.Values, entry.Key);
                        }
                        else
                        {
                            var table = LocalizationEditorReaders.ReadAssets(source.Copy());
                            step.Path = table.AssetPath;
                            InspectAsset(step, table.Values, entry.Key, expected);
                        }
                        if (step.Status == State.Missing) continue;
                        if (owner != null)
                            report.Problem = $"Duplicate key '{entry.Key}' for {code} at {owner.Path ?? owner.Address} and {step.Path ?? step.Address}.";
                        owner = step;
                        if (step.Status == State.Available) report.Winner ??= step;
                    }
                    catch (Exception ex)
                    {
                        step.Status = State.Error;
                        step.Note = ex.Message;
                        report.Problem ??= "A table could not be checked. Review its connection in Sources.";
                    }
                }
                if (report.Steps.Count == start) report.Add(code, null);
                // The runtime also loads the rest of the fallback chain. A broken or
                // ambiguous later table can prevent publication even after a direct hit.
            }
            if (report.Problem != null) report.Winner = null;
            return report;
        }

        internal static EntryDiagnostics Live(LocalizationRuntime runtime, string channelId, string setId,
            LocalizationEntryDefinition entry, Type expected = null)
        {
            var report = new EntryDiagnostics();
            if (runtime == null || !runtime.IsInitialized || runtime.IsReleased)
            {
                report.Problem = "Initialize localization in Play Mode or check saved data.";
                return report;
            }
            var definition = runtime.DiagnosticDefinition;
            if (definition.Index.Resolve(new LocalizationEntryReference(channelId, entry.Id), out var location) != LocalizationReferenceStatus.Found
                || location.SetId != setId || location.Kind != entry.Kind || location.Key != entry.Key)
            {
                report.Problem = "The running project has a different entry or route. Check the config or restart Play Mode.";
                return report;
            }

            var snapshot = runtime.GetChannel(channelId);
            report.Requested = snapshot.RequestedLanguage;
            var failure = runtime.LastSetFailure;
            if (failure.Channel == channelId && failure.Set == setId)
                report.PreviousFailure = failure.Requested + " · " + failure.Message;
            if (!snapshot.Sets.TryGetValue(setId, out var prepared))
            {
                report.Problem = "Set not loaded. Acquire it with AcquireSetAsync or choose At startup in Sources.";
                return report;
            }

            var kind = Kind(entry);
            var chain = definition.Channels[channelId].Chain(report.Requested);
            if (chain[0] != report.Requested)
                report.Steps.Add(new Step { Language = report.Requested, Status = State.NoTable, Note = "Language unavailable in this channel" });
            bool text = kind == LocalizationSourceKind.TextTable;
            prepared.Text.TryGetValue(entry.Key, out var value);
            LocalizationSourceLease selected = null;
            if (!text && prepared.Assets.TryGetValue(entry.Key, out var assets))
                selected = assets.FirstOrDefault(c => c.Asset != null && (expected == null || expected.IsInstanceOfType(c.Asset))).Owner;

            foreach (string code in chain)
            {
                int start = report.Steps.Count;
                if (text && value.Language == code && (value.LanguagePackId != null || value.WorksheetSource != null))
                {
                    var overlay = report.Add(code, value.WorksheetSource);
                    overlay.Provider = value.LanguagePackId == null ? "Google Sheets" : "Language pack";
                    overlay.Address = value.LanguagePackId ?? value.WorksheetSource.Address;
                    overlay.Status = State.Available;
                    overlay.Preview = Preview(value.Text);
                    report.Winner = overlay;
                }
                else if (channelId == runtime.MainChannelId && code == report.Requested)
                {
                    var pack = runtime.LanguagePacks.FirstOrDefault(p => p.IsAddition && p.Language == code);
                    if (pack != null)
                        report.Steps.Add(new Step { Language = code, Provider = "Language pack", Address = pack.PackId,
                            Status = text ? State.NoTranslation : State.TextOnly });
                }
                for (int i = 0; i < prepared.Sources.Count; i++)
                {
                    var request = prepared.Requests[i];
                    if (request.Language != code || request.Source.Kind != kind) continue;
                    var lease = prepared.Sources[i];
                    var step = report.Add(code, request.Source);
                    if (text) InspectText(step, lease.Data.Text, entry.Key);
                    else InspectAsset(step, lease.Data.Assets, entry.Key, expected);
                    if (step.Status == State.Available && (text ? code == value.Language : ReferenceEquals(selected, lease)))
                        report.Winner ??= step;
                }
                if (report.Steps.Count == start) report.Add(code, null);
            }
            return report;
        }

        private Step Add(string code, LocalizationSourceReference source, bool resolvePath = true)
        {
            var step = new Step { Language = code, Provider = source?.ProviderId, Address = source?.Address };
            Steps.Add(step);
            if (resolvePath && source != null && source.IsProjectTable)
            {
                // A live lookup must never call a reader or start a provider. Only resolve
                // the current editor path, which may have changed since initialization.
                try
                {
                    step.Path = source.ProviderId == LocalizationSourceReference.ResourcesProvider
                        ? LocalizationEditorReaders.ResolveResourcePath(source)
                        : AssetDatabase.GUIDToAssetPath(source.LoadKey);
                    if (string.IsNullOrEmpty(step.Path)) step.Path = null;
                }
                catch (Exception error) { step.Note = "Editor path unavailable. " + error.Message; }
            }
            return step;
        }

        private static LocalizationSourceKind Kind(LocalizationEntryDefinition entry) => entry.Kind == LocalizationEntryKind.Text
            ? LocalizationSourceKind.TextTable : LocalizationSourceKind.AssetTable;

        private static string Preview(string text) => text?.Length > 180 ? text.Substring(0, 180) + "…" : text;

        private static void InspectText(Step step, IReadOnlyDictionary<string, string> values, string key)
        {
            if (!values.TryGetValue(key, out string text)) step.Status = State.Missing;
            else if (string.IsNullOrEmpty(text)) step.Status = State.Empty;
            else
            {
                step.Status = State.Available;
                step.Preview = Preview(text);
                if (string.IsNullOrWhiteSpace(text)) step.Note = "Whitespace only";
            }
        }

        private static void InspectAsset(Step step, IReadOnlyDictionary<string, Object> values, string key, Type expected)
        {
            if (!values.TryGetValue(key, out var asset)) step.Status = State.Missing;
            else if (asset == null) step.Status = State.Unassigned;
            else if (expected != null && !expected.IsInstanceOfType(asset))
            {
                step.Status = State.WrongType;
                step.Note = $"Expected {expected.Name}, found {asset.GetType().Name}";
            }
            else
            {
                step.Status = State.Available;
                step.Preview = asset.name + "  ·  " + asset.GetType().Name;
            }
        }
    }
}
