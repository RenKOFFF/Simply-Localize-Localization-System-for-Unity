using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using SimplyLocalize.Pluralization;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    public sealed class ProjectCoverageView : ScrollView, IDisposable
    {
        private readonly LocalizationProjectConfig config;
        private readonly string channelId, setId;
        private readonly ILocalizationEditorTextReader textReader;
        private readonly ILocalizationEditorAssetReader assetReader;
        private readonly LocalizationPluralRules pluralRules;
        private readonly VisualElement rows;
        private readonly ListView warnings;
        private readonly HelpBox status;
        private readonly DropdownField content, language;
        private readonly Label issuesTitle;
        private readonly Foldout breakdown;
        private readonly Button saveDrafts;
        private readonly CodeScanSession codeSession;
        private readonly bool ownsSession;
        internal event Action SaveDrafts;
        private List<CoverageWarning> issues = new();
        internal event Action<CoverageWarning> OpenIssue;
        public CoverageReport Report { get; private set; }
        public ProjectCoverageView(LocalizationProjectConfig config, string channelId = null, string setId = null,
            ILocalizationEditorTextReader textReader = null, ILocalizationEditorAssetReader assetReader = null, LocalizationPluralRules pluralRules = null)
            : this(null, config, channelId, setId, textReader, assetReader, pluralRules) { }

        internal ProjectCoverageView(CodeScanSession session, LocalizationProjectConfig config, string channelId, string setId,
            ILocalizationEditorTextReader textReader, ILocalizationEditorAssetReader assetReader, LocalizationPluralRules pluralRules = null)
        {
            ownsSession = session == null;
            codeSession = session ?? new CodeScanSession(config);
            this.config = config; this.channelId = channelId; this.setId = setId; this.textReader = textReader; this.assetReader = assetReader; this.pluralRules = pluralRules;
            name = "projectCoverage"; style.flexGrow = 1; style.paddingLeft = style.paddingRight = 16; style.paddingTop = 12;
            var toolbar = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            content = new DropdownField(new List<string> { "Text", "Assets" }, 0) { name = "coverageContent" };
            language = new DropdownField(new List<string> { "All languages" }, 0) { name = "coverageLanguage" };
            content.RegisterValueChangedCallback(_ => Render()); language.RegisterValueChangedCallback(_ => Render());
            toolbar.Add(content); toolbar.Add(language);
            toolbar.Add(new Button(Reload) { text = "Check saved data", name = "refreshCoverage" });
            saveDrafts = new Button(() => SaveDrafts?.Invoke()) { name = "saveCoverageDrafts" };
            LanguagePickerStyle.Primary(saveDrafts); SetPendingDraftCount(0); toolbar.Add(saveDrafts); Add(toolbar);
            status = new HelpBox("", HelpBoxMessageType.Info) { name = "coverageStatus" }; Add(status);
            rows = new VisualElement { name = "coverageRows", style = { flexDirection = FlexDirection.Row, marginTop = 6 } }; Add(rows);
            issuesTitle = LanguagePickerStyle.Heading(""); Add(issuesTitle);
            warnings = new ListView { name = "coverageWarnings", virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                selectionType = SelectionType.None, fixedItemHeight = 36, makeItem = MakeIssue, bindItem = BindIssue };
            Add(warnings);
            breakdown = new Foldout { text = "By language", value = false }; Add(breakdown);
            Add(new LocalizationCodeSearchView(codeSession) { style = { marginTop = 20 } });
            foreach (var child in contentContainer.Children()) child.style.flexShrink = 0;
            RegisterCallback<AttachToPanelEvent>(_ => LocalizationProjectUndo.Changed += Reload);
            RegisterCallback<DetachFromPanelEvent>(_ => Dispose()); Reload();
        }
        internal void SetPendingDraftCount(int count)
        {
            saveDrafts.style.display = count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            saveDrafts.text = count == 1 ? "Save 1 draft and check" : "Save " + count + " drafts and check";
        }

        public void Reload()
        {
            if (panel != null) { codeSession.Invalidate(); codeSession.EnsureCurrent(); }
            Report = ProjectCoverageAnalyzer.Analyze(config, channelId, setId, textReader, assetReader, pluralRules);
            var choices = new List<string> { "All languages" };
            choices.AddRange(Report.TextCoverage.Concat(Report.AssetCoverage).Select(row => row.LanguageCode).Distinct());
            string previous = language.value;
            language.choices = choices;
            language.SetValueWithoutNotify(choices.Contains(previous) ? previous : choices[0]);
            Render();
        }

        private void Render()
        {
            bool text = content.index == 0;
            var kind = text ? LocalizationEntryKind.Text : LocalizationEntryKind.Asset;
            var all = text ? Report.TextCoverage : Report.AssetCoverage;
            var totals = all.Where(row => language.index <= 0 || row.LanguageCode == language.value).ToList();
            bool known = totals.Count > 0;
            status.messageType = Report.IsComplete ? HelpBoxMessageType.Info : HelpBoxMessageType.Error;
            status.text = !Report.IsComplete ? "Saved data has errors. Check the issues for Text and Assets."
                : "Saved data · Each entry is counted once per language.";
            rows.Clear();
            AddTotal("Direct", known, totals.Sum(row => row.TranslatedCount));
            AddTotal("Via fallback", known, totals.Sum(row => row.FallbackCount));
            AddTotal("Unavailable", known, totals.Sum(row => row.UnavailableCount));

            issues = Report.Warnings.Where(w => (!w.Kind.HasValue || w.Kind == kind) &&
                    (language.index <= 0 || w.LanguageCode == null || w.LanguageCode == language.value))
                .OrderByDescending(w => w.Level).ThenByDescending(w => w.Unavailable)
                .ThenBy(w => w.Key, StringComparer.Ordinal).ThenBy(w => w.LanguageCode, StringComparer.Ordinal).ToList();
            issuesTitle.text = issues.Count == 0 ? "No issues" : "Issues (" + issues.Count + ")";
            warnings.style.display = issues.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            warnings.itemsSource = issues;
            warnings.style.height = Math.Min(280, issues.Count * 56);
            warnings.Rebuild();
            breakdown.contentContainer.Clear();
            foreach (var row in totals)
                breakdown.Add(new Label(row.DisplayName + " · " + row.TranslatedCount + " direct   " + row.FallbackCount +
                    " via fallback   " + row.UnavailableCount + " unavailable") { style = { whiteSpace = WhiteSpace.Normal } });
        }

        private void AddTotal(string title, bool known, int count)
        {
            var card = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minWidth = 0, marginRight = 6 } };
            LanguagePickerStyle.Card(card);
            card.Add(new Label(title)); card.Add(LanguagePickerStyle.Heading(known ? count.ToString() : "—"));
            rows.Add(card);
        }

        private VisualElement MakeIssue()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingTop = 5, paddingBottom = 5 } };
            var description = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minWidth = 0 } };
            description.Add(new Label { name = "issueKey", enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } });
            description.Add(new Label { name = "issueSummary", enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, opacity = 0.85f } });
            description.RegisterCallback<ClickEvent>(e =>
            {
                if (e.button == 0 && row.userData is CoverageWarning w && w.EntryId != null) OpenIssue?.Invoke(w);
            });
            row.Add(description);
            var badge = new Label { name = "issueLanguage" }; LanguagePickerStyle.Badge(badge); row.Add(badge);
            row.Add(new Button(() => OpenIssue?.Invoke((CoverageWarning)row.userData)) { text = "Open", name = "openCoverageIssue" });
            return row;
        }

        private void BindIssue(VisualElement row, int index)
        {
            var issue = issues[index]; row.userData = issue;
            row.tooltip = issue.Message;
            row.Q<Label>("issueKey").text = issue.Summary == null ? issue.Message : issue.Key;
            var summary = row.Q<Label>("issueSummary");
            summary.text = issue.Summary; summary.style.display = issue.Summary == null ? DisplayStyle.None : DisplayStyle.Flex;
            var badge = row.Q<Label>("issueLanguage");
            badge.text = issue.LanguageCode; badge.style.display = issue.LanguageCode == null ? DisplayStyle.None : DisplayStyle.Flex;
            row.Q<Button>().style.display = issue.EntryId != null && OpenIssue != null ? DisplayStyle.Flex : DisplayStyle.None;
        }
        public void Dispose()
        {
            LocalizationProjectUndo.Changed -= Reload;
            if (ownsSession) codeSession.Cancel();
        }
    }
}
