using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class PlayerSheetSettingsView : VisualElement
    {
        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        private readonly WorksheetLinkField releaseLink = new("Release link", "playerSheetUrl");
        private TextField url => releaseLink.Input;
        private readonly VisualElement publishingOptions = new() { name = "publishingOptions" };
        private readonly WorksheetLinkField publisherLink = new("Editable tab link", "publishingUrl");
        private TextField writeUrl => publisherLink.Input;
        private readonly Label status = Plain("playerSheetStatus"), sharing = Plain("releaseSharing");
        private readonly VisualElement review = new();
        private readonly Button applyLink, open, publish, configurePublishing, disconnectPublishing, publishOnly;
        private readonly Func<string, Stopwatch, CancellationToken, Task<string>> read;
        private bool editingPublisher, allowPublishOnly;
        private TranslationTableLibrary.Table table;
        private GoogleSheetBinding working, release;
        private GoogleSheetPublication plan;
        private PlayerSheetLink saved;
        private CancellationTokenSource pending;
        private static GoogleSheetsApi Session => GoogleSheetsSession.instance.Current;
        private static Label Plain(string name) => new() { name = name, enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };

        internal PlayerSheetSettingsView(LocalizationProjectConfig config, string channel,
            Func<string, Stopwatch, CancellationToken, Task<string>> read = null)
        {
            this.config = config; this.channel = channel; this.read = read ?? PlayerSheetDownload.Fetch;
            LanguagePickerStyle.Card(this);
            Add(LanguagePickerStyle.Heading("Release worksheet")); Add(releaseLink);
            url.tooltip = "Paste a tab link, published CSV, short link, or file ID with #gid.";

            Add(publishingOptions); publishingOptions.Add(publisherLink);
            writeUrl.tooltip = "Copy the regular tab link from the file that produced this CSV.";
            var options = Actions(publishingOptions);
            Action(options, "Cancel", () => { ClosePublishingOptions(); return Task.CompletedTask; });
            disconnectPublishing = Action(options, "Disconnect publishing", () => {
                CheckCurrent(); SetPublisher(null); Refresh(); return Task.CompletedTask;
            });

            var links = Actions(this);
            applyLink = Action(links, "Apply link", CheckAccess); applyLink.name = "playerSheetCheck";
            publish = Action(links, "Publish…", () => Preview(Session, pending.Token)); publish.name = "sheetsPublish";
            LanguagePickerStyle.Primary(publish);
            configurePublishing = Action(links, "Enable publishing…", () => {
                editingPublisher = true; publisherLink.ShowSaved(CurrentPublisher()?.Url);
                Buttons(); writeUrl.Focus(); return Task.CompletedTask;
            });
            configurePublishing.name = "configurePublishing";
            publishOnly = Action(links, "Use for publishing only", () => {
                BindForPublishing(new GoogleWorksheet(CanonicalInput())); return Task.CompletedTask;
            });
            publishOnly.tooltip = "Use this editable worksheet without a download source until game access is verified.";
            open = Action(links, "Open", () => {
                Application.OpenURL(DocumentLink() ?? CanonicalInput()); return Task.CompletedTask;
            });
            var more = new ToolbarMenu { text = "More", name = "releaseActions" };
            links.Add(more);
            more.menu.AppendAction("Use working worksheet", _ => { url.value = WorksheetAddress.Parse(working.Target.Url).Compact; },
                _ => MenuStatus(working?.Target != null));
            more.menu.AppendAction("Create release file…", async _ => await Run(async () => {
                var target = await Session.CreateRelease(Application.productName + " – Translations", TabName(), pending.Token);
                pending.Token.ThrowIfCancellationRequested(); BindForPublishing(target);
            }), _ => MenuStatus(Session != null && release?.Target == null && saved == null));
            more.menu.AppendAction("Add release tab to this file", async _ => await Run(async () => {
                var file = new GoogleWorksheet(DocumentLink().Split('#')[0] + "#gid=0");
                var target = await Session.AddReleaseTab(file, TabName(), pending.Token);
                pending.Token.ThrowIfCancellationRequested(); BindForPublishing(target);
            }), _ => MenuStatus(Session != null && DocumentLink() != null && release?.Target == null && saved == null));
            more.menu.AppendSeparator();
            more.menu.AppendAction("Unlink release", async _ => await Run(() => {
                CheckCurrent(); SetPublisher(null); Save(null); Refresh(); return Task.CompletedTask;
            }), _ => MenuStatus(release?.Target != null || saved != null));
            Add(sharing); Add(status); Add(review);
            url.RegisterValueChangedCallback(_ => {
                ClearReview(); ClosePublishingOptions(); allowPublishOnly = false;
                status.text = string.IsNullOrWhiteSpace(url.value) ? "" : "Apply this link to check game access."; Buttons();
            });
            writeUrl.RegisterValueChangedCallback(_ => { ClearReview(); Buttons(); });
            RegisterCallback<AttachToPanelEvent>(_ => { Undo.undoRedoPerformed += Refresh; Refresh(); });
            RegisterCallback<DetachFromPanelEvent>(_ => { Undo.undoRedoPerformed -= Refresh; pending?.Cancel(); });
        }

        private static DropdownMenuAction.Status MenuStatus(bool enabled) =>
            enabled ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;

        private string TabName() => table.Path.Split('/').Last();

        private static VisualElement Actions(VisualElement parent)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            parent.Add(row); return row;
        }

        private Button Action(VisualElement row, string label, Func<Task> action)
        {
            var button = new Button(async () => await Run(action)) { text = label };
            row.Add(button); return button;
        }

        private async Task Run(Func<Task> action)
        {
            if (pending != null) return;
            using var source = new CancellationTokenSource();
            pending = source; SetEnabled(false);
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { ClearReview(); status.text = e.Message; }
            finally { pending = null; SetEnabled(true); Buttons(); }
        }

        internal void Select(TranslationTableLibrary.Table selected)
        {
            table = selected;
            Refresh();
        }

        private void Refresh()
        {
            pending?.Cancel(); LoadSavedLinks();
            status.text = LinkStatus(); Buttons();
        }

        private void LoadSavedLinks()
        {
            ClearReview();
            if (table == null) return;
            working = new GoogleSheetBinding(config, channel, table);
            release = new GoogleSheetBinding(config, channel, table, release: true);
            saved = FindSaved();
            ShowLink(CurrentSource);
            ClosePublishingOptions(); allowPublishOnly = false;
        }

        private PlayerSheetLink FindSaved() => config.PlayerSheets?.FirstOrDefault(s => s.Channel == channel && s.Set == table?.SetId
            && s.Columns.Any(c => table.Addresses.TryGetValue(c.Language, out string address) && c.Address == address));

        private void CheckCurrent()
        {
            release.CheckCurrent();
            if (FindSaved() != saved) throw new InvalidOperationException("The saved game link changed. Reopen this table and try again.");
        }

        private void ClosePublishingOptions()
        {
            editingPublisher = false; publisherLink.ShowSaved(null);
        }

        internal void WorkingSynchronized()
        {
            working = new GoogleSheetBinding(config, channel, table);
            if (plan == null) return;
            ClearReview(); status.text = "Working tab synchronized. Preview the release again.";
        }

        internal void ModeChanged()
        {
            if (plan == null && pending == null) status.text = LinkStatus();
        }

        private void ShowLink(string value)
        {
            url.label = IsCsv(value) ? "Release CSV" : "Release link";
            releaseLink.ShowSaved(value);
        }

        private string LinkStatus()
        {
            if (saved == null) return release?.Target == null ? "" : "Publishing connected. Apply the link to check game access.";
            return config.SheetUpdates == SheetUpdateMode.Off ? "Game link saved. Updates are off."
                : config.SheetUpdates == SheetUpdateMode.Background ? "Game link saved. Updates apply on the next launch."
                : "Game link saved. Updates are checked at every launch.";
        }

        private string CurrentSource
        {
            get
            {
                string editable = release?.Target?.Url;
                if (saved == null || editable != null && PlayerSheetLink.CsvUrl(editable) == saved.Url) return editable;
                return saved.Url;
            }
        }

        private bool IsCsv(string value)
        {
            try { return WorksheetAddress.Parse(value, CurrentSource).IsCsv; }
            catch (FormatException) { return false; }
        }

        private string CanonicalInput()
        {
            try
            {
                string input = WorksheetAddress.Parse(url.value, CurrentSource).DownloadUrl;
                if (!IsCsv(url.value)) _ = new GoogleWorksheet(input);
                return input;
            }
            catch (FormatException) { return null; }
        }

        private GoogleWorksheet CurrentPublisher() => CurrentPublisher(CanonicalInput(), IsCsv(url.value));

        private GoogleWorksheet CurrentPublisher(string input, bool csv)
        {
            var target = release?.Target;
            if (input == null || target == null) return null;
            if (!csv) return input == PlayerSheetLink.CsvUrl(target.Url) ? target : null;
            if (input != saved?.Url) return null;
            try { CheckPublishedTab(input, target); return target; }
            catch (FormatException) { return null; }
        }

        internal static void CheckPublishedTab(string csvUrl, GoogleWorksheet target)
        {
            if (target == null) return;
            var uri = new Uri(csvUrl);
            if (uri.AbsolutePath.EndsWith("/export", StringComparison.Ordinal) && new GoogleWorksheet(csvUrl).Document != target.Document)
                throw new FormatException("Copy the editable tab link from the file that produced this CSV.");
            var query = uri.Query;
            var match = System.Text.RegularExpressions.Regex.Match(query, @"[?&]gid=(\d+)(?:&|$)");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var csvGid) || csvGid != target.Gid)
                throw new FormatException($"The CSV is for tab {match.Groups[1].Value}, but the release link is for tab {target.Gid}. Copy the editable link from the tab that produced this CSV.");
        }

        private string DocumentLink()
        {
            try
            {
                var address = WorksheetAddress.Parse(url.value, CurrentSource);
                if (address.Published) return null;
                return address.Gid.HasValue ? new GoogleWorksheet(address.DownloadUrl).Url : address.DocumentUrl + "/edit";
            }
            catch (FormatException) { return null; }
        }

        internal void Buttons()
        {
            if (table == null) { style.display = DisplayStyle.None; return; }
            style.display = DisplayStyle.Flex;
            string input = CanonicalInput();
            bool csv = input != null && IsCsv(url.value);
            var target = CurrentPublisher();
            bool connected = target != null;
            var candidate = !csv && input != null ? new GoogleWorksheet(input) : target;
            bool direct = candidate != null && candidate.Url == working?.Target?.Url;
            open.SetEnabled(DocumentLink() != null || input != null);
            applyLink.text = input != null && input == saved?.Url && !editingPublisher ? "Check access" : "Apply link";
            applyLink.SetEnabled(!string.IsNullOrWhiteSpace(url.value) && (!editingPublisher || !string.IsNullOrWhiteSpace(writeUrl.value)));
            configurePublishing.style.display = csv && !editingPublisher ? DisplayStyle.Flex : DisplayStyle.None;
            disconnectPublishing.style.display = connected ? DisplayStyle.Flex : DisplayStyle.None;
            configurePublishing.text = connected ? "Edit publishing…" : "Enable publishing…";
            publishingOptions.style.display = csv && editingPublisher ? DisplayStyle.Flex : DisplayStyle.None;
            publishOnly.style.display = allowPublishOnly && !csv && input != null ? DisplayStyle.Flex : DisplayStyle.None;
            publish.style.display = connected && !editingPublisher ? DisplayStyle.Flex : DisplayStyle.None;
            publish.SetEnabled(connected && Session != null && !direct);
            publish.tooltip = direct ? "Working edits are already live." : Session == null ? "Connect your Google account to publish." : "Review saved Unity translations before publishing.";
            sharing.text = direct ? "This is also the working tab. Saved edits are available to download immediately."
                : candidate != null && candidate.Document == working?.Target?.Document
                    ? "Both tabs are in one file. Sharing the whole file exposes both tabs. You can publish just the release tab as CSV." : "";
            sharing.style.display = sharing.text.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void SetPublisher(GoogleWorksheet target)
        {
            if (target != null) release.Link(target);
            else if (release.Target != null) release.Unlink();
        }

        private void BindForPublishing(GoogleWorksheet target)
        {
            CheckCurrent(); SetPublisher(target); Save(null); Refresh();
        }

        internal Task Check() => Run(CheckAccess);

        private async Task CheckAccess()
        {
            var token = pending.Token;
            var address = await GoogleWorksheet.Resolve(url.value, CurrentSource, TabName(), Session, token);
            token.ThrowIfCancellationRequested();
            string csvUrl = address.DownloadUrl;
            bool csvOnly = address.IsCsv;
            GoogleWorksheet target;
            if (!csvOnly) target = new GoogleWorksheet(csvUrl);
            else if (editingPublisher)
            {
                var writer = await GoogleWorksheet.Resolve(writeUrl.value, release?.Target?.Url, TabName(), Session, token);
                if (writer.IsCsv) throw new FormatException("Paste the editable tab link to enable publishing.");
                target = new GoogleWorksheet(writer.DownloadUrl);
                CheckPublishedTab(csvUrl, target);
            }
            else target = CurrentPublisher(csvUrl, true);
            status.text = "Checking access without Google sign-in…";
            releaseLink.ShowDraft(address.Compact);
            allowPublishOnly = !csvOnly;
            var csv = await read(csvUrl, Stopwatch.StartNew(), token);
            token.ThrowIfCancellationRequested();
            var schema = new PlayerSheetSchema(table.Addresses.Keys);
            var data = EditorProjectTextData.Load(config, channel, table.SetId);
            foreach (var e in data.Entries)
                foreach (var lang in table.Addresses.Keys)
                    if (data.TryGetDirect(e.Key, lang, out var cell) && TranslationTableLibrary.Contains(table, table.SetId, lang, cell.Source))
                        schema.Add(e.Key, e.Value, lang, cell.Value);
            schema.Read(csv, new LocalizationRuntimeOptions().MaxTextEntries, out var count);
            CheckCurrent(); SetPublisher(target);
            Save(new PlayerSheetLink { Channel = channel, Set = table.SetId, Url = csvUrl,
                Columns = table.Addresses.Select(p => new PlayerSheetLink.Column { Language = p.Key, Address = p.Value }).ToArray() });
            ShowLink(csvOnly ? csvUrl : target.Url);
            allowPublishOnly = false; ClosePublishingOptions(); ClearReview();
            status.text = $"{count} matching keys · {table.Addresses.Count} languages. " + LinkStatus();
        }

        private void Save(PlayerSheetLink link)
        {
            config.PlayerSheets ??= new();
            config.PlayerSheets.Remove(saved);
            if (link != null) config.PlayerSheets.Add(link);
            saved = link; Persist();
        }

        internal async Task Preview(GoogleSheetsApi api, CancellationToken token)
        {
            LoadSavedLinks(); Buttons(); status.text = "Comparing saved Unity translations with the release worksheet…";
            var next = await GoogleSheetPublication.Preview(config, channel, table, working, release, api, token);
            token.ThrowIfCancellationRequested();
            ShowPublication(next);
        }

        internal void ShowPublication(GoogleSheetPublication next)
        {
            ClearReview();
            plan = next;
            var changes = plan.Diff.Changes.OrderBy(c => c.Key, StringComparer.Ordinal).ThenBy(c => c.Column).ToList();
            status.text = changes.Count == 0 && plan.Grid.Setup.Count == 0 ? plan.Grid.Title + " · Already up to date." : "Release worksheet · " + plan.Grid.Title;
            if (changes.Count == 0 && plan.Grid.Setup.Count == 0) return;
            foreach (var step in plan.Grid.Setup) review.Add(new Label(step) { enableRichText = false });
            var detail = Plain("releaseChangeDetail");
            var list = new ListView { name = "releaseChanges", fixedItemHeight = 24, itemsSource = changes, selectionType = SelectionType.Single };
            var apply = Action(review, "Publish selected", async () => {
                var current = plan; ClearReview();
                await current.Apply(pending.Token); status.text = "Published to " + current.Grid.Title + ".";
            });
            apply.name = "releaseApply";
            void Count()
            {
                if (plan == null) return;
                int count = changes.Count(d => d.Choice == SheetChoice.Unity);
                apply.text = count > 0 ? $"Publish selected ({count})" : "Apply worksheet setup";
                apply.SetEnabled(count > 0 || plan.Grid.Setup.Count > 0);
            }
            list.makeItem = () => {
                var toggle = new Toggle();
                toggle.RegisterValueChangedCallback(e => {
                    if (toggle.userData is SheetDifference d) { d.Choice = e.newValue ? SheetChoice.Unity : SheetChoice.Sheet; Count(); }
                });
                toggle.RegisterCallback<PointerDownEvent>(_ => {
                    if (toggle.userData is SheetDifference d) detail.text = Describe(d);
                });
                return toggle;
            };
            list.bindItem = (item, index) => {
                var toggle = (Toggle)item; var d = changes[index]; toggle.userData = d;
                toggle.text = d.Key + "  ·  " + (d.Column ?? (d.Unity == null ? "Remove key" : "Add key"));
                toggle.SetValueWithoutNotify(d.Choice == SheetChoice.Unity);
            };
            list.RegisterSelectionChanged(selected => { if (selected.FirstOrDefault() is SheetDifference d) detail.text = Describe(d); });
            list.style.height = Math.Min(6, changes.Count) * 24;
            if (changes.Count > 0)
            {
                review.Insert(0, list); review.Insert(1, detail); list.selectedIndex = 0; detail.text = Describe(changes[0]);
            }
            Count();
        }

        private static string Describe(SheetDifference d)
        {
            string Value(JToken v) => v is JObject row ? string.Join("\n", row.Properties().Select(p => p.Name + "    " + (string)p.Value)) : (string)v ?? "—";
            return "In release\n" + Value(d.Sheet) + "\nAfter publishing\n" + Value(d.Unity);
        }

        private void ClearReview() { plan = null; review.Clear(); }
        private void Persist() { EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config); }
    }
}
