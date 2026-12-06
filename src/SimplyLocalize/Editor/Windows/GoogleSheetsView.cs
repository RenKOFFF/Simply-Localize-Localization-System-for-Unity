using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class GoogleSheetsView : VisualElement
    {
        private static GoogleSheetsApi Session => GoogleSheetsSession.instance.Current;
        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        private readonly Action changed;
        private readonly TextField url = new("Worksheet URL");
        private readonly Foldout worksheet = new() { text = "Worksheet link", name = "worksheetLink" };
        private readonly Label status = new() { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
        private readonly HelpBox storageWarning = new("", HelpBoxMessageType.Warning);
        private readonly VisualElement body = new();
        private readonly GoogleSheetPreviewView review;
        private readonly Button link, unlink, open, connect, preview, apply;
        private CancellationTokenSource pending;
        private TranslationTableLibrary.Table table;
        private GoogleSheetBinding binding;
        private GoogleSheetSync plan;

        internal GoogleSheetsView(LocalizationProjectConfig config, string channel, string set, Action changed)
        {
            this.config = config; this.channel = channel; this.changed = changed;
            name = "googleSheets"; Add(body);
            var settings = new VisualElement();
            LanguagePickerStyle.Card(settings);
            body.Add(settings);
            var heading = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 8 } };
            settings.Add(heading);
            var title = LanguagePickerStyle.Heading("Worksheet sync");
            title.style.flexGrow = 1; heading.Add(title);
            var tables = new TranslationTableLibrary(config, channel, onlySet: set).Tables
                .Where(t => t.Provider == LocalizationSourceReference.ResourcesProvider).OrderBy(t => t.Path, StringComparer.Ordinal).ToList();
            if (tables.Count == 0) { settings.Add(new Label("Add a Resources text table to link a worksheet.")); return; }
            open = new Button(() => Application.OpenURL(binding.Target.Url)) { text = "Open worksheet" };
            heading.Add(open);
            var picker = new PopupField<TranslationTableLibrary.Table>("Text table", tables, 0, t => t.Path, t => t.Path);
            picker.RegisterValueChangedCallback(e => SelectTable(e.newValue)); settings.Add(picker);
            url.name = "sheetsUrl"; url.tooltip = "Copy the URL with gid from the worksheet tab.";
            settings.Add(worksheet); worksheet.Add(url);
            var linkActions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            worksheet.Add(linkActions);
            link = new Button(() => Run(_ => { binding.Link(new GoogleWorksheet(url.value)); SelectTable(table); return Task.CompletedTask; }))
                { text = "Save link", name = "sheetsLink" }; linkActions.Add(link);
            unlink = new Button(() => Run(_ => { binding.Unlink(); SelectTable(table); return Task.CompletedTask; }))
                { text = "Unlink", name = "sheetsUnlink", tooltip = "Forget the link and its last sync. Both copies of the translations are kept." };
            linkActions.Add(unlink);
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 8 } };
            settings.Add(actions);
            connect = new Button(() => Run(async ct =>
            {
                if (Session != null) { GoogleSheetsSession.instance.Disconnect(); Clear(); status.text = "Disconnected."; return; }
                var path = EditorUtility.OpenFilePanel("Select Google OAuth Desktop app client JSON", "", "json");
                if (path.Length == 0) return;
                status.text = "Complete Google sign-in in your browser.";
                var grant = await GoogleSheetsApi.Connect(path, ct);
                ct.ThrowIfCancellationRequested();
                GoogleSheetsSession.instance.SignIn(grant);
                status.text = "Connected. Preview to compare the saved translations.";
            })) { name = "sheetsConnect", tooltip = "Sign in using a Desktop app OAuth client with the Google Sheets API enabled." };
            preview = new Button(() => Run(async ct =>
            {
                Clear(); status.text = "Reading worksheet…";
                ShowPreview(await GoogleSheetSync.Preview(config, channel, table, binding, Session, ct));
            })) { text = "Preview sync", name = "sheetsPreview" };
            LanguagePickerStyle.Primary(preview); actions.Add(preview); actions.Add(connect);
            status.name = "sheetsStatus"; status.style.marginTop = 8;
            settings.Add(status); settings.Add(storageWarning);
            apply = new Button(() => Run(async ct =>
            {
                var current = plan; Clear(); status.text = "Synchronizing…";
                await current.Apply(ct); changed?.Invoke(); status.text = "Synchronized with " + current.Grid.Title + ".";
            })) { text = "Apply sync", name = "sheetsApply" };
            LanguagePickerStyle.Primary(apply);
            review = new GoogleSheetPreviewView(apply, UpdateButtons); body.Add(review);
            url.RegisterValueChangedCallback(_ => { Clear(); UpdateButtons(); });
            RegisterCallback<DetachFromPanelEvent>(_ => pending?.Cancel());
            SelectTable(tables[0]);
        }

        private void SelectTable(TranslationTableLibrary.Table selectedTable)
        {
            table = selectedTable; Clear(); binding = null; url.SetValueWithoutNotify("");
            try
            {
                binding = new GoogleSheetBinding(config, channel, table);
                url.SetValueWithoutNotify(binding.Target?.Url ?? "");
                worksheet.value = binding.Target == null;
                status.text = binding.Target == null ? "Paste the worksheet tab URL, then save the link."
                    : Session == null ? "Worksheet linked. Connect your Google account to preview changes." : "Worksheet linked.";
            }
            catch (Exception e) { status.text = e.Message; }
            UpdateButtons();
        }

        internal void ShowPreview(GoogleSheetSync previewPlan)
        {
            plan = previewPlan;
            review.Show(plan);
            status.style.display = plan.NeedsApply ? DisplayStyle.None : DisplayStyle.Flex;
            status.text = plan.NeedsApply ? "" : plan.Grid.Title + "  ·  Up to date.";
            UpdateButtons();
        }

        private void Clear()
        {
            plan = null; review.Show(null);
            status.style.display = DisplayStyle.Flex;
        }
        private void UpdateButtons()
        {
            bool saved = binding?.Target != null && url.value == binding.Target.Url;
            open.style.display = saved ? DisplayStyle.Flex : DisplayStyle.None;
            link.SetEnabled(binding != null && !string.IsNullOrWhiteSpace(url.value) && !saved);
            unlink.SetEnabled(binding?.Target != null);
            var session = Session;
            storageWarning.text = GoogleSheetsSession.instance.StorageWarning;
            storageWarning.style.display = string.IsNullOrEmpty(storageWarning.text) ? DisplayStyle.None : DisplayStyle.Flex;
            connect.text = session == null ? "Connect Google account" : "Disconnect";
            if (session == null) LanguagePickerStyle.Primary(connect);
            else
            {
                connect.style.backgroundColor = StyleKeyword.Null;
                connect.style.color = StyleKeyword.Null;
            }
            preview.style.display = saved && session != null ? DisplayStyle.Flex : DisplayStyle.None;
            preview.SetEnabled(saved && session != null);
            apply.SetEnabled(saved && session != null && plan?.NeedsApply == true && plan.Merge.Changes.All(d => d.Choice != SheetChoice.Unresolved));
        }
        private async void Run(Func<CancellationToken, Task> action)
        {
            if (pending != null) return;
            using var source = new CancellationTokenSource(); pending = source; body.SetEnabled(false);
            try { await action(source.Token); }
            catch (Exception e) { Clear(); status.text = e.Message; }
            finally { pending = null; body.SetEnabled(true); UpdateButtons(); }
        }
    }
}
