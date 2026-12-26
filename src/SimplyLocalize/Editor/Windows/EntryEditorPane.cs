using System;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    // Keep Save and Discard reachable even when the language list is long.
    internal sealed class EntryEditorPane : VisualElement
    {
        internal readonly ScrollView Details;
        internal readonly Button Save;
        private readonly Button discard;
        private readonly VisualElement actions, sidebar;
        private readonly VisualElement keyControls = new() { style = { flexShrink = 0 } };
        private readonly bool text;

        internal EntryEditorPane(LocalizationEntryKind kind, Action commit, Action revert, VisualElement sidebar,
            Func<string, bool> create, VisualElement table = null)
        {
            text = kind == LocalizationEntryKind.Text;
            this.sidebar = sidebar;
            if (table != null) keyControls.Add(table);
            keyControls.Add(NewKeyRow(kind, create));
            sidebar.Add(keyControls);
            style.minWidth = 280;
            style.minHeight = 0;
            Details = new ScrollView
            {
                name = text ? "textDetails" : "assetDetails",
                style = { flexGrow = 1, minHeight = 0, paddingLeft = 16, paddingRight = 16, paddingTop = 12, paddingBottom = 8 }
            };
            Add(Details);
            actions = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, flexShrink = 0, paddingLeft = 16, paddingTop = 4, paddingBottom = 6 }
            };
            Save = new Button(commit) { text = "Save changes", name = text ? "saveText" : "saveAsset" };
            LocalizationEditorStyle.Primary(Save);
            actions.Add(Save);
            discard = new Button(revert) { text = "Discard", name = text ? "discardText" : "discardAsset" };
            actions.Add(discard);
            Add(actions);
            SetActions(false, false);
        }

        internal void ShowPrompt(bool firstKey)
        {
            if (!firstKey)
            {
                Details.Add(new Label(text ? "Select a key to edit its translations." : "Select a key to edit its assets.")
                    { style = { whiteSpace = WhiteSpace.Normal } });
                return;
            }
            Details.Add(LocalizationEditorStyle.Heading(text ? "Localize text" : "Localize an asset"));
            Details.Add(new Label(text ? "Enter a key such as Menu/Play, then add translations by language."
                : "Enter a key such as Menu/Logo, then assign assets by language.")
                { style = { whiteSpace = WhiteSpace.Normal, marginTop = 4, marginBottom = 6 } });
            Details.Add(keyControls);
        }

        internal void RestoreSidebar()
        {
            if (keyControls.parent != sidebar) sidebar.Add(keyControls);
        }

        internal void SetActions(bool visible, bool dirty, int otherDrafts = 0)
        {
            actions.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            Save.text = otherDrafts == 0 ? "Save changes" : $"Save all ({otherDrafts + (dirty ? 1 : 0)})";
            Save.SetEnabled(dirty || otherDrafts > 0);
            discard.text = otherDrafts == 0 ? "Discard" : "Discard current";
            discard.SetEnabled(dirty);
        }

        private static VisualElement NewKeyRow(LocalizationEntryKind kind, Func<string, bool> create)
        {
            bool text = kind == LocalizationEntryKind.Text;
            var row = new VisualElement
            {
                style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingTop = 4, paddingBottom = 6, flexShrink = 0 }
            };
            var key = new TextField
            {
                name = text ? "newTextKey" : "newAssetKey",
                tooltip = text ? "New text key, e.g. Menu/Play" : "New asset key, e.g. Menu/Logo",
                style = { flexGrow = 1, minWidth = 0, height = 24 }
            };
            var add = new Button(() => { if (create(key.value)) key.value = ""; })
            {
                name = text ? "addTextKey" : "addAssetKey", text = "Add key", style = { height = 24, flexShrink = 0 }
            };
            add.SetEnabled(false);
            key.RegisterValueChangedCallback(e => add.SetEnabled(!string.IsNullOrWhiteSpace(e.newValue)));
            row.Add(key);
            row.Add(add);
            return row;
        }
    }
}
