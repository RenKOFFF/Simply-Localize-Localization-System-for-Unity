using System;
using System.Collections.Generic;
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
    internal sealed class WorksheetLinkField : VisualElement
    {
        internal readonly TextField Input;
        private readonly ToolbarMenu copy = new() { text = "Copy" };
        private string savedLink, savedText;
        internal bool ShowsSavedLink => savedLink != null && Input.value == savedText;

        internal WorksheetLinkField(string label, string name)
        {
            style.flexDirection = FlexDirection.Row;
            style.alignItems = Align.FlexStart;
            Input = new TextField(label) { name = name, multiline = true };
            Input.style.flexGrow = 1; Input.style.flexBasis = 0; Input.style.minWidth = 0;
            Input.Q(className: TextField.inputUssClassName).style.whiteSpace = WhiteSpace.Normal;
            copy.name = name + "Copy";
            copy.menu.AppendAction("Full link", _ => EditorGUIUtility.systemCopyBuffer = Address().FullLink);
            copy.menu.AppendAction("File ID", _ => EditorGUIUtility.systemCopyBuffer = Address().Document,
                _ => Available(Address()?.Published == false));
            copy.menu.AppendAction("Publication ID", _ => EditorGUIUtility.systemCopyBuffer = Address().Document,
                _ => Available(Address()?.Published == true));
            copy.menu.AppendAction("Tab ID (gid)", _ => EditorGUIUtility.systemCopyBuffer = Address().Gid.Value.ToString(),
                _ => Available(Address()?.Gid.HasValue == true));
            Add(Input); Add(copy);
            Input.RegisterValueChangedCallback(_ => UpdateCopy());
            UpdateCopy();
        }

        private static DropdownMenuAction.Status Available(bool show) =>
            show ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Hidden;

        private WorksheetAddress Address()
        {
            try { return WorksheetAddress.Parse(Input.value, savedLink); }
            catch (FormatException) { return null; }
        }

        private void UpdateCopy() => copy.SetEnabled(Address() != null);

        internal void ShowSaved(string value)
        {
            savedLink = value;
            savedText = string.IsNullOrEmpty(value) ? "" : WorksheetAddress.Parse(value).Compact;
            ShowDraft(savedText);
        }

        internal void ShowDraft(string text)
        {
            Input.SetValueWithoutNotify(text);
            UpdateCopy();
        }
    }

    internal sealed class GoogleSheetsView : VisualElement
    {
        private static GoogleSheetsApi Session => GoogleSheetsSession.instance.Current;
        private readonly LocalizationProjectConfig config;
        private readonly string channel;
        private readonly Action changed;
        private readonly WorksheetLinkField workingLink = new("Tab link", "sheetsUrl");
        private TextField url => workingLink.Input;
        private readonly PopupField<string> mode = new("Google Sheets updates", new List<string> {
            "Off", "In background", "Wait at every launch" }, 0) { name = "sheetUpdateMode" };
        private readonly Label status = new() { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
        private readonly HelpBox storageWarning = new("", HelpBoxMessageType.Warning);
        private readonly VisualElement body = new();
        private readonly GoogleSheetPreviewView review;
        private readonly PlayerSheetSettingsView playerSettings;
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

            var heading = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 8 } };
            settings.Add(heading);
            var title = LanguagePickerStyle.Heading("Working worksheet");
            title.tooltip = "Two-way sync between the selected Unity table and the translators’ worksheet.";
            title.style.flexGrow = 1; heading.Add(title);
            var tables = new TranslationTableLibrary(config, channel, onlySet: set).Tables
                .Where(t => t.Provider == LocalizationSourceReference.ResourcesProvider).OrderBy(t => t.Path, StringComparer.Ordinal).ToList();
            playerSettings = new PlayerSheetSettingsView(config, channel);

            body.Add(mode);
            mode.tooltip = "Project-wide. Background downloads apply next launch. Wait checks Google before showing translations on each launch and falls back to local text on failure.";
            void ShowMode() => mode.SetValueWithoutNotify(mode.choices[(int)config.SheetUpdates]);
            ShowMode();
            mode.RegisterValueChangedCallback(_ => {
                Undo.RecordObject(config, "Change Google Sheets updates");
                config.SheetUpdates = (SheetUpdateMode)mode.index;
                playerSettings.ModeChanged();
                EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config);
            });
            RegisterCallback<AttachToPanelEvent>(_ => { Undo.undoRedoPerformed += ShowMode; ShowMode(); });
            RegisterCallback<DetachFromPanelEvent>(_ => Undo.undoRedoPerformed -= ShowMode);

            if (tables.Count == 0)
            {
                body.Add(settings);
                settings.Add(new Label("Add a Resources text table to link a worksheet."));
                return;
            }
            open = new Button(() => Application.OpenURL(binding.Target.Url)) { text = "Open" };
            heading.Add(open);
            var picker = new PopupField<TranslationTableLibrary.Table>("Text table", tables, 0, t => t.Path, t => t.Path);
            picker.RegisterValueChangedCallback(e => SelectTable(e.newValue));
            body.Add(picker);
            body.Add(settings);
            url.tooltip = "Paste a tab link, short link, or spreadsheet ID with #gid.";
            settings.Add(workingLink);
            var linkActions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            settings.Add(linkActions);
            link = new Button(() => Run(async ct => {
                var address = await GoogleWorksheet.Resolve(url.value, binding.Target?.Url, table.Path.Split('/').Last(), Session, ct);
                ct.ThrowIfCancellationRequested();
                binding.Link(new GoogleWorksheet(address.DownloadUrl)); SelectTable(table);
            }))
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
                binding = new GoogleSheetBinding(config, channel, table);
                workingLink.ShowSaved(binding.Target?.Url);
                ShowPreview(await GoogleSheetSync.Preview(config, channel, table, binding, Session, ct));
            })) { text = "Compare with Unity", name = "sheetsPreview" };
            LanguagePickerStyle.Primary(preview); actions.Add(preview); actions.Add(connect);
            status.name = "sheetsStatus"; status.style.marginTop = 8;
            settings.Add(status); settings.Add(storageWarning);
            apply = new Button(() => Run(async ct =>
            {
                var current = plan; Clear(); status.text = "Synchronizing…";
                await current.Apply(ct); playerSettings.WorkingSynchronized(); changed?.Invoke(); status.text = "Synchronized with " + current.Grid.Title + ".";
            })) { text = "Apply sync", name = "sheetsApply" };
            LanguagePickerStyle.Primary(apply);
            review = new GoogleSheetPreviewView(apply, UpdateButtons); body.Add(review); body.Add(playerSettings);
            url.RegisterValueChangedCallback(_ => { Clear(); UpdateButtons(); });
            RegisterCallback<DetachFromPanelEvent>(_ => pending?.Cancel());
            SelectTable(tables[0]);
        }

        private void SelectTable(TranslationTableLibrary.Table selectedTable)
        {
            table = selectedTable; Clear(); binding = null; workingLink.ShowSaved(null);

            try
            {
                playerSettings.Select(table);
                binding = new GoogleSheetBinding(config, channel, table);
                workingLink.ShowSaved(binding.Target?.Url);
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
            bool saved = binding?.Target != null && workingLink.ShowsSavedLink;
            open.style.display = saved ? DisplayStyle.Flex : DisplayStyle.None;
            link.SetEnabled(binding != null && !string.IsNullOrWhiteSpace(url.value) && !saved);
            unlink.SetEnabled(binding?.Target != null);
            playerSettings.Buttons();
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
