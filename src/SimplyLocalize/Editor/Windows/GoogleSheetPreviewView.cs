using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class GoogleSheetPreviewView : VisualElement
    {
        private readonly Label summary = new() { name = "sheetsSummary", enableRichText = false };
        private readonly Foldout setup = new();
        private readonly ListView setupRows, changes;
        private readonly VisualElement columns, detail = new() { name = "sheetsDetail" };
        private readonly Action choiceChanged;
        private GoogleSheetSync plan;
        private List<SheetDifference> ordered = new();

        internal GoogleSheetPreviewView(Button apply, Action choiceChanged)
        {
            this.choiceChanged = choiceChanged;
            LocalizationEditorStyle.Card(this);
            var heading = Row();
            var title = LocalizationEditorStyle.Heading("Sync preview"); title.style.flexGrow = 1;
            heading.Add(title); heading.Add(apply); Add(heading);
            summary.style.whiteSpace = WhiteSpace.Normal; summary.style.marginBottom = 6; Add(summary);

            setupRows = new ListView { fixedItemHeight = 24, makeItem = () => Cell(""),
                bindItem = (el, i) => { var text = plan.Grid.Setup[i]; ((Label)el).text = text; el.tooltip = text; } };
            setup.Add(setupRows); Add(setup);

            columns = ChangeRow(true); Add(columns);
            changes = new ListView(ordered, 25, () => ChangeRow(false), BindChange)
                { name = "sheetsChanges", showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly };
            changes.RegisterSelectionChanged(_ => ShowDetail());
            Add(changes); Add(detail);
            detail.style.marginTop = 8;
        }

        private static VisualElement Row() => new() { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

        private static Label Cell(string text) => new(text) { enableRichText = false, style = {
            flexGrow = 1, flexBasis = 0, minWidth = 0, marginLeft = 4, marginRight = 4,
            overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } };

        private static VisualElement ChangeRow(bool header)
        {
            var row = Row();
            var key = Cell(header ? "Key" : ""); row.Add(key);
            var field = Cell(header ? "Change" : ""); field.style.width = 100; field.style.flexGrow = 0; field.style.flexBasis = StyleKeyword.Auto; row.Add(field);
            var direction = Cell(header ? "Direction" : ""); direction.style.width = 116; direction.style.flexGrow = 0; direction.style.flexBasis = StyleKeyword.Auto; row.Add(direction);
            if (header) { row.style.height = 24; row.style.unityFontStyleAndWeight = FontStyle.Bold; }
            return row;
        }

        private void BindChange(VisualElement row, int i)
        {
            var d = ordered[i];
            var key = (Label)row.ElementAt(0); key.text = d.Key; key.tooltip = d.Key;
            var field = (Label)row.ElementAt(1);
            field.text = d.Column == "Key" ? "Rename" : d.Column;
            if (d.Column == null)
                field.text = d.Choice == SheetChoice.Unresolved ? "Edit / delete"
                    : (d.Choice == SheetChoice.Unity ? d.Unity : d.Sheet) == null ? "Delete key" : "Add key";
            var direction = (Label)row.ElementAt(2);
            direction.text = d.Choice == SheetChoice.Unresolved ? "Conflict" : d.Choice == SheetChoice.Unity ? "To Google Sheets" : "To Unity";
            direction.style.color = d.Choice == SheetChoice.Unresolved
                ? new StyleColor(EditorGUIUtility.isProSkin ? new Color(1f, .76f, .4f) : new Color(.53f, .28f, .04f))
                : new StyleColor(StyleKeyword.Null);
        }

        internal void Show(GoogleSheetSync next)
        {
            changes.ClearSelection();
            plan = next;
            ordered = next == null ? new List<SheetDifference>() : next.Merge.Changes
                .OrderByDescending(d => d.Conflict).ThenBy(d => d.Key, StringComparer.Ordinal).ThenBy(d => d.Column, StringComparer.Ordinal).ToList();
            changes.itemsSource = ordered; changes.Rebuild();
            changes.style.height = 25 * Math.Min(ordered.Count, 6) + 2;
            columns.style.display = changes.style.display = ordered.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            var setupItems = next?.Grid.Setup;
            int count = setupItems?.Count ?? 0;
            setupRows.itemsSource = setupItems; setupRows.Rebuild(); setupRows.style.height = 24 * Math.Min(count, 4) + 2;
            setup.text = "Worksheet setup (" + count + ")";
            setup.SetValueWithoutNotify(count > 0 && ordered.Count == 0);
            setup.style.display = count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            style.display = next?.NeedsApply == true ? DisplayStyle.Flex : DisplayStyle.None;
            if (ordered.Count > 0) changes.selectedIndex = 0;
            ShowDetail(); UpdateSummary();
        }

        private void UpdateSummary()
        {
            if (plan == null) return;
            var parts = new List<string>();
            foreach (var group in ordered.GroupBy(d => d.Choice).OrderBy(g => g.Key))
            {
                string label = group.Key == SheetChoice.Unity ? " to send" : group.Key == SheetChoice.Sheet ? " to receive"
                    : group.Count() == 1 ? " unresolved conflict" : " unresolved conflicts";
                parts.Add(group.Count() + label);
            }
            if (parts.Count == 0 && plan.Grid.Setup.Count == 0) parts.Add("Versions match. Apply to save this comparison.");
            summary.text = string.Join("   ·   ", new[] { plan.Grid.Title }.Concat(parts));
        }

        private void ShowDetail()
        {
            detail.Clear();
            var d = changes.selectedItem as SheetDifference;
            detail.style.display = d == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (d == null) return;
            var key = LocalizationEditorStyle.Heading(d.Key); key.enableRichText = false; key.style.whiteSpace = WhiteSpace.Normal;
            AddCopyMenu(key, "Copy key");
            detail.Add(key);
            AddComparison("Field", "Unity", "Google Sheets", true);
            if (d.Column != null) AddComparison(d.Column, (string)d.Unity, (string)d.Sheet);
            else
            {
                var left = d.Unity as JObject; var right = d.Sheet as JObject;
                var fields = (left ?? right).Properties().Select(p => p.Name).Where(name => name != "Key").ToList();
                if (fields.Count == 0) fields.Add("Key");
                foreach (string field in fields) AddComparison(field, (string)left?[field], (string)right?[field]);
            }
            if (!d.Conflict) return;
            var choices = Row(); choices.style.marginTop = 6;
            void AddChoice(string text, SheetChoice side)
            {
                var button = new Button(() => {
                    d.Choice = side; changes.RefreshItems(); ShowDetail(); UpdateSummary(); choiceChanged();
                }) { text = text };
                button.SetEnabled(d.Choice != side); choices.Add(button);
            }
            AddChoice("Use Unity version", SheetChoice.Unity); AddChoice("Use worksheet version", SheetChoice.Sheet);
            detail.Add(choices);
        }

        private void AddComparison(string field, string unity, string sheet, bool heading = false)
        {
            var row = Row(); row.style.alignItems = Align.FlexStart; row.style.paddingTop = row.style.paddingBottom = 3;
            var name = Cell(field); name.style.width = 64; name.style.flexBasis = StyleKeyword.Auto; name.style.flexGrow = 0; row.Add(name);
            foreach (var text in new[] { unity, sheet })
            {
                var value = Cell(text ?? "—"); value.style.whiteSpace = WhiteSpace.Normal; row.Add(value);
                if (!heading && text != null) AddCopyMenu(value, "Copy value");
            }
            if (heading) row.style.unityFontStyleAndWeight = FontStyle.Bold;
            else { row.style.borderTopWidth = 1; row.style.borderTopColor = new Color(.5f, .5f, .5f, .28f); }
            detail.Add(row);
        }

        private static void AddCopyMenu(Label label, string action)
        {
            label.AddManipulator(new ContextualMenuManipulator(e =>
                e.menu.AppendAction(action, _ => EditorGUIUtility.systemCopyBuffer = label.text)));
        }
    }
}
