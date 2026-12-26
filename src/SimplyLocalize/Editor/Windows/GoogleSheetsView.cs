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
            style.alignItems = Align.Center;
            Input = new TextField(label) { name = name, multiline = true };
            Input.labelElement.style.minWidth = 0;
            Input.labelElement.style.width = 98;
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

        private void UpdateCopy()
        {
            bool available = Address() != null;
            copy.SetEnabled(available);
            copy.style.display = available ? DisplayStyle.Flex : DisplayStyle.None;
        }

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
        private readonly PopupField<string> mode = new("Game updates", new List<string> {
            "Off", "In background", "Wait at every launch" }, 0) { name = "sheetUpdateMode" };
        private readonly Label status = new() { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
        private readonly HelpBox storageWarning = new("", HelpBoxMessageType.Warning);
        private readonly VisualElement body = new();
        private readonly GoogleSheetPreviewView review;
        private readonly PlayerSheetSettingsView playerSettings;
        private readonly Button link, unlink, open, connect, preview, apply;
        private Button primary;
        private CancellationTokenSource pending;
        private TranslationTableLibrary.Table table;
        private GoogleSheetBinding binding;
        private GoogleSheetSync plan;

        internal GoogleSheetsView(LocalizationProjectConfig config, string channel, string set, Action changed)
        {
            this.config = config; this.channel = channel; this.changed = changed;
            name = "googleSheets"; Add(body);
            var settings = new VisualElement();
            LocalizationEditorStyle.Card(settings);

            var title = LocalizationEditorStyle.Heading("Working worksheet");
            title.tooltip = "Two-way sync between the selected Unity table and the translators’ worksheet.";
            var heading = LocalizationEditorStyle.Header(title);
            settings.Add(heading);
            TranslationTableLibrary library;
            try { library = new TranslationTableLibrary(config, channel, onlySet: set); }
            catch (InvalidOperationException failure)
            {
                body.Add(new HelpBox(failure.Message, HelpBoxMessageType.Error));
                return;
            }
            var tables = library.Tables.Where(t => t.IsProjectTable).OrderBy(t => t.Path, StringComparer.Ordinal).ToList();
            playerSettings = new PlayerSheetSettingsView(config, channel);

            var scope = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            body.Add(scope);
            scope.Add(mode);
            mode.labelElement.style.minWidth = 0;
            mode.labelElement.style.width = 98;
            mode.style.flexGrow = 1; mode.style.flexBasis = 290;
            mode.tooltip = "Project-wide. Background downloads apply next launch. Wait checks Google before showing translations on each launch and falls back to local text on failure.";
            var waitWarning = new HelpBox("Linked tables wait for Google Sheets on first use. Choose “In background” to start with local translations.",
                HelpBoxMessageType.Warning) { name = "sheetStartupWarning" };
            body.Add(waitWarning);
            void ShowMode()
            {
                mode.SetValueWithoutNotify(mode.choices[(int)config.SheetUpdates]);
                waitWarning.style.display = config.SheetUpdates == SheetUpdateMode.WaitAtStartup ? DisplayStyle.Flex : DisplayStyle.None;
            }
            ShowMode();
            mode.RegisterValueChangedCallback(_ => {
                Undo.RecordObject(config, "Change Google Sheets updates");
                config.SheetUpdates = (SheetUpdateMode)mode.index;
                ShowMode();
                playerSettings.ModeChanged();
                EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config);
            });
            RegisterCallback<AttachToPanelEvent>(_ => { Undo.undoRedoPerformed += ShowMode; ShowMode(); });
            RegisterCallback<DetachFromPanelEvent>(_ => Undo.undoRedoPerformed -= ShowMode);

            if (tables.Count == 0)
            {
                body.Add(settings);
                settings.Add(new Label("Add a Resources or Addressables text table to link a worksheet."));
                return;
            }
            open = new Button(() => Application.OpenURL(binding.Target.Url)) { text = "Open" };
            heading.Add(open);
            var all = new TranslationTableLibrary.Table { Path = "All tables" };
            var choices = new List<TranslationTableLibrary.Table> { all };
            choices.AddRange(tables);
            var picker = new PopupField<TranslationTableLibrary.Table>("Text table", choices, tables.Count == 1 ? 1 : 0,
                t => t.Path, t => t.Path) { name = "sheetsTable" };
            picker.labelElement.style.minWidth = 0; picker.labelElement.style.width = 68;
            picker.style.flexGrow = 1; picker.style.flexBasis = 290; picker.style.marginRight = 12;
            scope.Insert(0, picker);
            var single = new VisualElement();
            single.Add(settings);
            var batch = new GoogleSheetBatchView(config, channel, library, tables, () => Session, Connect,
                t => picker.value = t, busy => scope.SetEnabled(!busy), changed);
            url.tooltip = "Paste a tab link, short link, or spreadsheet ID with #gid.";
            settings.Add(workingLink);
            link = new Button(() => Run(async ct => {
                var address = await GoogleWorksheet.Resolve(url.value, binding.Target?.Url, table.Path.Split('/').Last(), Session, ct);
                ct.ThrowIfCancellationRequested();
                binding.Link(new GoogleWorksheet(address.DownloadUrl)); SelectTable(table);
            }))
                { text = "Save link", name = "sheetsLink" }; workingLink.Add(link);
            unlink = new Button(() => Run(_ => { binding.Unlink(); SelectTable(table); return Task.CompletedTask; }))
                { text = "Unlink", name = "sheetsUnlink", tooltip = "Forget the link and its last sync. Both copies of the translations are kept." };
            heading.Add(unlink);
            connect = new Button(() => Run(async ct =>
            {
                if (Session != null) { GoogleSheetsSession.instance.Disconnect(); ClearPreview(); status.text = "Disconnected."; return; }
                status.text = "Complete Google sign-in in your browser.";
                await Connect(ct);
                status.text = Session != null ? "Connected. " + WorkingStatus() : "Sign-in cancelled.";
            })) { name = "sheetsConnect" };
            preview = new Button(() => Run(async ct =>
            {
                ClearPreview(); status.text = "Reading worksheet…";
                binding = new GoogleSheetBinding(config, channel, table);
                workingLink.ShowSaved(binding.Target?.Url);
                ShowPreview(await GoogleSheetSync.Preview(config, channel, table, binding, Session, ct));
            })) { text = "Compare with Unity", name = "sheetsPreview" };
            workingLink.Add(preview); heading.Add(connect);
            status.name = "sheetsStatus"; status.style.marginTop = 8;
            settings.Add(status); settings.Add(storageWarning);
            apply = new Button(() => Run(async ct =>
            {
                var current = plan; ClearPreview(); status.text = "Synchronizing…";
                await current.Apply(ct); playerSettings.WorkingSynchronized(); changed?.Invoke(); status.text = "Synchronized with " + current.Grid.Title + ".";
            })) { text = "Apply sync", name = "sheetsApply" };
            review = new GoogleSheetPreviewView(apply, UpdateButtons); single.Add(review); single.Add(playerSettings);
            url.RegisterValueChangedCallback(_ => { ClearPreview(); status.text = WorkingStatus(); UpdateButtons(); });
            RegisterCallback<DetachFromPanelEvent>(_ => pending?.Cancel());
            void SelectScope(TranslationTableLibrary.Table choice)
            {
                if (choice == all)
                {
                    if (single.parent != null) single.RemoveFromHierarchy();
                    body.Add(batch); batch.Overview();
                }
                else
                {
                    if (batch.parent != null) batch.RemoveFromHierarchy();
                    SelectTable(choice);
                    if (single.parent == null) body.Add(single);
                }
            }
            picker.RegisterValueChangedCallback(e => SelectScope(e.newValue));
            SelectScope(picker.value);
        }

        private static async Task Connect(CancellationToken ct)
        {
            var path = EditorUtility.OpenFilePanel("Select Google OAuth Desktop app client JSON", "", "json");
            if (path.Length == 0) return;
            var grant = await GoogleSheetsApi.Connect(path, ct);
            ct.ThrowIfCancellationRequested();
            GoogleSheetsSession.instance.SignIn(grant);
        }

        private void SelectTable(TranslationTableLibrary.Table selectedTable)
        {
            table = selectedTable; ClearPreview(); binding = null; workingLink.ShowSaved(null);

            try
            {
                playerSettings.Select(table);
                binding = new GoogleSheetBinding(config, channel, table);
                workingLink.ShowSaved(binding.Target?.Url);
                status.text = WorkingStatus();
            }
            catch (Exception e) { status.text = e.Message; }
            UpdateButtons();
        }

        private string WorkingStatus()
        {
            if (workingLink.ShowsSavedLink)
                return Session == null ? "Connect your Google account to compare translations." : "Worksheet linked.";
            return string.IsNullOrWhiteSpace(url.value) ? "Paste the translators’ tab link to sync changes with Unity."
                : "Save the link before comparing translations.";
        }

        internal void ShowPreview(GoogleSheetSync previewPlan)
        {
            plan = previewPlan;
            review.Show(plan);
            status.style.display = plan.NeedsApply ? DisplayStyle.None : DisplayStyle.Flex;
            status.text = plan.NeedsApply ? "" : plan.Grid.Title + "  ·  Up to date.";
            UpdateButtons();
        }

        private void ClearPreview()
        {
            plan = null; review.Show(null);
            status.style.display = DisplayStyle.Flex;
        }
        private void UpdateButtons()
        {
            RefreshSyncActions(Session != null);
            playerSettings.Buttons();
            storageWarning.text = GoogleSheetsSession.instance.StorageWarning;
            storageWarning.style.display = string.IsNullOrEmpty(storageWarning.text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        internal void RefreshSyncActions(bool signedIn)
        {
            bool saved = binding?.Target != null && workingLink.ShowsSavedLink;
            open.style.display = saved ? DisplayStyle.Flex : DisplayStyle.None;
            link.style.display = saved ? DisplayStyle.None : DisplayStyle.Flex;
            link.SetEnabled(binding != null && !string.IsNullOrWhiteSpace(url.value) && !saved);
            unlink.style.display = binding?.Target != null ? DisplayStyle.Flex : DisplayStyle.None;
            unlink.SetEnabled(binding?.Target != null);
            connect.text = signedIn ? "Disconnect account" : "Connect Google account…";
            connect.tooltip = signedIn ? "Sign out of Google for this project. Worksheet links are kept."
                : "Sign in using a Desktop app OAuth client with the Google Sheets API enabled.";
            preview.style.display = saved && signedIn ? DisplayStyle.Flex : DisplayStyle.None;
            preview.SetEnabled(saved && signedIn);
            bool reviewing = plan?.NeedsApply == true;
            apply.SetEnabled(saved && signedIn && reviewing && plan.Merge.Changes.All(d => d.Choice != SheetChoice.Unresolved));
            SetPrimary(!signedIn ? connect : link.enabledSelf ? link : apply.enabledSelf ? apply
                : preview.enabledSelf && !reviewing ? preview : null);
        }

        private void SetPrimary(Button next)
        {
            if (primary == next) return;
            if (primary != null) LocalizationEditorStyle.Primary(primary, false);
            primary = next;
            if (primary != null) LocalizationEditorStyle.Primary(primary);
        }
        private async void Run(Func<CancellationToken, Task> action)
        {
            if (pending != null) return;
            using var source = new CancellationTokenSource(); pending = source; body.SetEnabled(false);
            try { await action(source.Token); }
            catch (Exception e) { ClearPreview(); status.text = e.Message; }
            finally { pending = null; body.SetEnabled(true); UpdateButtons(); }
        }
    }
}
