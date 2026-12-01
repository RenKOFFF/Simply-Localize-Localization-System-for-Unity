using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class TranslationLibraryView : VisualElement
    {
        private readonly Label heading;
        private readonly ListView list;
        private bool syncing;
        private readonly PopupField<TranslationTableLibrary.Scope> compact;
        private readonly List<TranslationTableLibrary.Scope> scopes = new();
        private bool narrow;
        internal TranslationTableLibrary Library { get; private set; }
        internal TranslationTableLibrary.Scope Scope { get; private set; }
        internal event Action Changed;

        internal TranslationLibraryView()
        {
            name = "translationLibrary";
            heading = LanguagePickerStyle.Heading("Library"); Add(heading);
            list = new ListView(scopes, 25, () => new Label { enableRichText = false }, (row, i) =>
            {
                var item = scopes[i];
                var label = (Label)row;
                label.text = item == null ? "All translations" :
                    (item.Table == null ? "▾  " : "") + item.Path.Split('/').Last();
                label.tooltip = Format(item);
                label.style.paddingLeft = 7 + (item?.Path.Count(c => c == '/') ?? 0) * 12;
            }) { name = "libraryTables", selectionType = SelectionType.Single };
            Add(list);
            list.RegisterSelectionChanged(_ => { if (!syncing && list.selectedIndex >= 0 && list.selectedIndex < scopes.Count) Pick(scopes[list.selectedIndex]); });
            scopes.Add(null);
            compact = new PopupField<TranslationTableLibrary.Scope>("Library", scopes, 0, Format, Format) { name = "compactLibrary" };
            compact.RegisterValueChangedCallback(e => Pick(e.newValue));
            Add(compact);
        }

        private static string Format(TranslationTableLibrary.Scope item) => item?.Path ?? "All translations";

        internal void Refresh(TranslationTableLibrary library)
        {
            var previous = Scope;
            Library = library;
            scopes.Clear(); scopes.Add(null); scopes.AddRange(library.Scopes);
            var match = previous == null ? null : library.Scopes.FirstOrDefault(s => previous.Table == null
                ? s.Table == null && s.Path == previous.Path
                : s.Table?.SetId == previous.Table.SetId && s.Table.Provider == previous.Table.Provider && s.Table.Pattern == previous.Table.Pattern);
            Scope = library.Tables.Count > 1 ? match : null;
            syncing = true;
            try { list.Rebuild(); Sync(); } finally { syncing = false; }
            SetNarrow(narrow);
        }

        internal void SetNarrow(bool value)
        {
            narrow = value;
            style.display = Library?.Tables.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            style.width = value ? StyleKeyword.Auto : new StyleLength(165);
            heading.style.display = value ? DisplayStyle.None : DisplayStyle.Flex;
            list.style.display = value ? DisplayStyle.None : DisplayStyle.Flex;
            compact.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
            list.style.flexGrow = 1;
        }

        internal void Pick(TranslationTableLibrary.Scope item)
        {
            if (Scope == item) return;
            Scope = item; Sync(); Changed?.Invoke();
        }

        private void Sync()
        {
            list.SetSelectionWithoutNotify(new[] { scopes.IndexOf(Scope) });
            compact.choices = scopes; compact.SetValueWithoutNotify(Scope);
        }
    }
}
