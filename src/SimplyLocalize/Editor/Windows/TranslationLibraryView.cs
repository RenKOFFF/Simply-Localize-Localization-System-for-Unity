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
        private readonly PopupField<TranslationTableLibrary.Scope> picker;
        private readonly List<TranslationTableLibrary.Scope> scopes = new();
        internal TranslationTableLibrary Library { get; private set; }
        internal TranslationTableLibrary.Scope Scope { get; private set; }
        internal event Action Changed;

        internal TranslationLibraryView()
        {
            name = "translationLibrary";
            scopes.Add(null);
            style.minWidth = 210;
            picker = new PopupField<TranslationTableLibrary.Scope>("Table", scopes, 0, Format, Format)
            { name = "libraryScope", tooltip = "Filter the key list by source table or folder. Search still covers all tables." };
            picker.labelElement.style.minWidth = 36;
            picker.labelElement.style.width = 36;
            picker.RegisterValueChangedCallback(e => Pick(e.newValue));
            Add(picker);
        }

        private static string Format(TranslationTableLibrary.Scope item) => item?.Path ?? "All tables";

        internal void Refresh(TranslationTableLibrary library)
        {
            var previous = Scope;
            Library = library;
            scopes.Clear(); scopes.Add(null); scopes.AddRange(library.Scopes);
            var match = previous == null ? null : library.Scopes.FirstOrDefault(s => previous.Table == null
                ? s.Table == null && s.Path == previous.Path
                : s.Table?.SetId == previous.Table.SetId && s.Table.Provider == previous.Table.Provider && s.Table.Pattern == previous.Table.Pattern);
            Scope = library.Tables.Count > 1 ? match : null;
            picker.choices = scopes;
            picker.SetValueWithoutNotify(Scope);
            style.display = library.Tables.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        internal void Pick(TranslationTableLibrary.Scope item)
        {
            if (Scope == item) return;
            Scope = item;
            picker.SetValueWithoutNotify(item);
            Changed?.Invoke();
        }
    }
}
