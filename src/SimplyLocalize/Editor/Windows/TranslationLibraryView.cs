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
        internal Func<bool> CanChange;
        private readonly bool showSingleTable;

        internal TranslationLibraryView(bool showSingleTable = false)
        {
            this.showSingleTable = showSingleTable;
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

        internal string OutsideTable(ChannelEntrySearch.Match match)
        {
            var sources = match.Entry.Sources;
            if (Scope == null || sources == null) return null;
            if (match.Language != null)
            {
                if (!sources.TryGetValue(match.Language, out var source)) return null;
                var owner = Library.Owner(match.Entry.SetId, match.Language, source);
                return owner == null || Scope.Tables.Contains(owner) ? null : owner.Path;
            }

            // A key or ID match belongs to the current scope if any of its languages does.
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                var owner = Library.Owner(match.Entry.SetId, source.Key, source.Value);
                if (owner == null) continue;
                if (Scope.Tables.Contains(owner)) return null;
                paths.Add(owner.Path);
            }
            return paths.Count == 0 ? null : string.Join(", ", paths);
        }

        internal void Refresh(TranslationTableLibrary library)
        {
            var previous = Scope;
            Library = library;
            scopes.Clear(); scopes.Add(null); scopes.AddRange(library.Scopes);
            Scope = showSingleTable || library.Tables.Count > 1 ? CurrentScope(previous) : null;
            picker.choices = scopes;
            picker.SetValueWithoutNotify(Scope);
            style.display = library.Tables.Count > (showSingleTable ? 0 : 1) ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private TranslationTableLibrary.Scope CurrentScope(TranslationTableLibrary.Scope previous) =>
            previous == null ? null : Library.Scopes.FirstOrDefault(s => previous.Table == null
                ? s.Table == null && s.Path == previous.Path
                : s.Table?.SetId == previous.Table.SetId && s.Table.Provider == previous.Table.Provider && s.Table.Pattern == previous.Table.Pattern);

        internal void ResetScope()
        {
            Scope = null;
            picker.SetValueWithoutNotify(null);
        }

        internal void Pick(TranslationTableLibrary.Scope item)
        {
            if (Scope == item) return;
            if (CanChange != null && !CanChange()) { picker.SetValueWithoutNotify(Scope); return; }
            // Saving a pending entry can refresh the catalog during CanChange.
            Scope = CurrentScope(item);
            picker.SetValueWithoutNotify(Scope);
            Changed?.Invoke();
        }
    }
}
