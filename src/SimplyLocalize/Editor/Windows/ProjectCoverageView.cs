using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using SimplyLocalize.Pluralization;
using UnityEditor;
using UnityEngine;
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
        private readonly VisualElement rows, languagesCard, issuesCard;
        private readonly ListView warnings;
        private readonly HelpBox status;
        private readonly DropdownField content, language;
        private readonly Label issuesTitle;
        private readonly Foldout breakdown;
        private readonly Button check, saveDrafts;
        private readonly CodeScanSession codeSession;
        internal event Action SaveDrafts;
        private List<CoverageWarning> issues = new();
        internal event Action<CoverageWarning> OpenIssue;
        internal event Action<CoverageWarning> InspectIssue;
        public CoverageReport Report { get; private set; }
        public ProjectCoverageView(LocalizationProjectConfig config, string channelId = null, string setId = null,
            ILocalizationEditorTextReader textReader = null, ILocalizationEditorAssetReader assetReader = null, LocalizationPluralRules pluralRules = null)
            : this(null, config, channelId, setId, textReader, assetReader, pluralRules) { }

        internal ProjectCoverageView(CodeScanSession session, LocalizationProjectConfig config, string channelId, string setId,
            ILocalizationEditorTextReader textReader, ILocalizationEditorAssetReader assetReader, LocalizationPluralRules pluralRules = null)
        {
            codeSession = session;
            this.config = config; this.channelId = channelId; this.setId = setId; this.textReader = textReader; this.assetReader = assetReader; this.pluralRules = pluralRules;
            name = "projectCoverage";
            LocalizationEditorStyle.Page(this);
            var toolbar = Row();
            toolbar.style.flexWrap = Wrap.Wrap;
            content = new DropdownField(new List<string> { "Text", "Assets" }, 0) { name = "coverageContent", style = { width = 100, marginRight = 8 } };
            language = new DropdownField(new List<string> { "All languages" }, 0) { name = "coverageLanguage", style = { width = 154 } };
            content.RegisterValueChangedCallback(_ => Render()); language.RegisterValueChangedCallback(_ => Render());
            toolbar.Add(content); toolbar.Add(language);
            toolbar.Add(new VisualElement { style = { flexGrow = 1 } });
            check = new Button(Reload) { text = "Check saved data", name = "refreshCoverage",
                tooltip = "Recheck the saved translations and assets. Pending drafts are excluded." };
            toolbar.Add(check);
            saveDrafts = new Button(() => SaveDrafts?.Invoke()) { name = "saveCoverageDrafts" };
            LocalizationEditorStyle.Primary(saveDrafts); SetPendingDraftCount(0); toolbar.Add(saveDrafts); Add(toolbar);
            status = new HelpBox("", HelpBoxMessageType.Error) { name = "coverageStatus" }; Add(status);
            rows = Row(); rows.name = "coverageRows"; rows.style.marginTop = LocalizationEditorStyle.Gap;
            rows.tooltip = "Each saved entry counts once per language."; Add(rows);
            languagesCard = new VisualElement(); LocalizationEditorStyle.Card(languagesCard); Add(languagesCard);
            breakdown = new Foldout { name = "coverageByLanguage", text = "By language", value = false };
            breakdown.Q<Toggle>().style.unityFontStyleAndWeight = FontStyle.Bold;
            languagesCard.Add(breakdown);
            issuesCard = new VisualElement(); LocalizationEditorStyle.Card(issuesCard); Add(issuesCard);
            issuesTitle = LocalizationEditorStyle.Heading(""); issuesCard.Add(issuesTitle);
            warnings = new ListView { name = "coverageWarnings", virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                selectionType = SelectionType.None, fixedItemHeight = 36, makeItem = MakeIssue, bindItem = BindIssue };
            warnings.style.marginTop = 8;
            issuesCard.Add(warnings);
            foreach (var child in contentContainer.Children()) child.style.flexShrink = 0;
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                LocalizationProjectUndo.Changed += Reload;
                codeSession?.EnsureCurrent();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
            Reload();
            breakdown.value = Report.TextCoverage.Count <= 6;
        }

        internal void SetPendingDraftCount(int count)
        {
            LocalizationEditorStyle.Primary(check, count == 0);
            if (count > 0) check.style.height = 28;
            saveDrafts.style.display = count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            saveDrafts.text = count == 1 ? "Save 1 draft and check" : "Save " + count + " drafts and check";
        }

        public void Reload()
        {
            if (panel != null && codeSession != null) { codeSession.Invalidate(); codeSession.EnsureCurrent(); }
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
            rows.Clear();
            AddTotal("Direct", known, totals.Sum(row => row.TranslatedCount), "Stored in the selected language.");
            AddTotal("Via fallback", known, totals.Sum(row => row.FallbackCount), "Supplied by a fallback language.");
            AddTotal("Unavailable", known, totals.Sum(row => row.UnavailableCount), "Missing even after checking fallback languages.");

            issues = Report.Warnings.Where(w => (!w.Kind.HasValue || w.Kind == kind) &&
                    (language.index <= 0 || w.LanguageCode == null || w.LanguageCode == language.value))
                .OrderByDescending(w => w.Level).ThenByDescending(w => w.Unavailable)
                .ThenBy(w => w.Key, StringComparer.Ordinal).ThenBy(w => w.LanguageCode, StringComparer.Ordinal).ToList();
            status.style.display = Report.IsComplete ? DisplayStyle.None : DisplayStyle.Flex;
            status.text = Report.IsComplete ? "" : issues.Any(w => w.Level == CoverageWarning.Severity.Error)
                ? "Saved data has errors. Review the issues below."
                : "Other languages or content types have errors. Check Text and Assets with All languages selected.";
            issuesTitle.text = issues.Count > 0 ? $"Issues ({issues.Count})" : "No issues in selection";
            issuesCard.style.display = issues.Count > 0 || known ? DisplayStyle.Flex : DisplayStyle.None;
            warnings.style.display = issues.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            warnings.itemsSource = issues;
            warnings.style.height = Math.Min(280, issues.Count * 56);
            warnings.Rebuild();
            breakdown.contentContainer.Clear();
            languagesCard.style.display = totals.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            if (totals.Count < 2) return;
            breakdown.Add(LanguageRow("Language", "Direct", "Via fallback", "Unavailable"));
            foreach (var row in totals)
                breakdown.Add(LanguageRow(row.DisplayName + "  ·  " + row.LanguageCode, $"{row.TranslatedCount} / {row.TotalCount}",
                    row.FallbackCount.ToString(), row.UnavailableCount.ToString(), row.Percentage));
        }

        private static VisualElement Row() => new() { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

        private static VisualElement LanguageRow(string title, string direct, string fallback, string missing, float? share = null)
        {
            var line = Row();
            line.style.minHeight = 30;
            line.style.flexShrink = 0;
            if (share.HasValue)
            {
                line.style.borderTopWidth = 1;
                line.style.borderTopColor = new Color(.5f, .5f, .5f, .22f);
            }
            line.Add(new Label(title) { enableRichText = false,
                style = { flexGrow = 1, flexBasis = 0, whiteSpace = WhiteSpace.Normal, marginRight = 8 } });
            var track = new VisualElement { style = { width = Length.Percent(22), height = 5, marginRight = 10 } };
            if (share.HasValue)
            {
                track.style.backgroundColor = new Color(.5f, .5f, .5f, .3f);
                track.Add(new VisualElement { style = { height = 5, width = Length.Percent(100 * share.Value),
                    backgroundColor = EditorGUIUtility.isProSkin ? new Color(.36f, .64f, .92f) : new Color(.15f, .38f, .66f) } });
            }
            line.Add(track);
            void Cell(string value, int width) => line.Add(new Label(value)
                { style = { width = width, flexShrink = 0, unityTextAlign = TextAnchor.MiddleRight } });
            Cell(direct, 96); Cell(fallback, 104); Cell(missing, 104);
            return line;
        }

        private void AddTotal(string title, bool known, int count, string hint)
        {
            var total = LocalizationEditorStyle.Metric(rows, title, "coverageCount" + rows.childCount);
            total.text = known ? count.ToString() : "—";
            total.parent.tooltip = hint;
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
            var badge = new Label { name = "issueLanguage" }; LocalizationEditorStyle.Badge(badge); row.Add(badge);
            row.Add(new Button(() => OpenIssue?.Invoke((CoverageWarning)row.userData)) { text = "Open", name = "openCoverageIssue" });
            row.Add(new Button(() => InspectIssue?.Invoke((CoverageWarning)row.userData))
                { text = "Why?", name = "inspectCoverageIssue", tooltip = "Show how this saved entry resolves in Diagnostics." });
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
            row.Q<Button>("openCoverageIssue").style.display = issue.EntryId != null && OpenIssue != null ? DisplayStyle.Flex : DisplayStyle.None;
            row.Q<Button>("inspectCoverageIssue").style.display = issue.EntryId != null && issue.LanguageCode != null &&
                InspectIssue != null ? DisplayStyle.Flex : DisplayStyle.None;
        }
        public void Dispose() => LocalizationProjectUndo.Changed -= Reload;
    }
}
