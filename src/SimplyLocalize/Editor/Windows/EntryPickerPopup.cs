using System;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal sealed class EntryPickerPopup : EditorWindow
    {
        internal static void Open(Rect anchor, LocalizationProjectConfig config, string channel, LocalizationEntryKind kind, Action<string> assign, string onlySet = null)
        {
            var popup = CreateInstance<EntryPickerPopup>();
            try
            {
                void Pick(string id) { assign(id); popup.Close(); }
                var root = popup.rootVisualElement;
                root.style.paddingLeft = root.style.paddingRight = 8;
                EntrySearchView browser = null;
                if (config != null)
                {
                    browser = new EntrySearchView(config, channel, kind, LocalizationEditorReaders.Text, (_, id, __) => Pick(id), onlySet);
                    root.Add(browser);
                }
                else root.Add(new Label("Set up localization to choose an entry."));
                root.Add(new Button(() => Pick(null)) { text = "None", tooltip = "Clear entry binding" });
                root.RegisterCallback<KeyDownEvent>(e =>
                {
                    if (e.keyCode == KeyCode.Escape) { e.StopPropagation(); popup.Close(); }
                });
                popup.ShowAsDropDown(anchor, new Vector2(440, 440));
                browser?.FocusSearch();
            }
            catch { DestroyImmediate(popup); throw; }
        }
    }
}
