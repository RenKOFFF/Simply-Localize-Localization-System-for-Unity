using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    internal static class LocalizationEditorStyle
    {
        internal const int Inset = 16;
        internal const int Gap = 12;
        internal const int ContentWidth = 960;

        internal static void Subtab(VisualElement tab, bool selected)
        {
            tab.style.minWidth = 56;
            if (selected)
            {
                tab.style.unityFontStyleAndWeight = FontStyle.Bold;
                tab.style.borderBottomWidth = 2;
                tab.style.borderBottomColor = new Color(0.2f, 0.5f, 0.9f);
            }
            else
            {
                tab.style.unityFontStyleAndWeight = StyleKeyword.Null;
                tab.style.borderBottomWidth = StyleKeyword.Null;
                tab.style.borderBottomColor = StyleKeyword.Null;
            }
        }

        internal static void Page(ScrollView page)
        {
            page.style.flexGrow = 1;
            page.style.paddingTop = Gap;
            page.style.paddingLeft = page.style.paddingRight = Inset;
            page.contentContainer.style.maxWidth = ContentWidth;
            page.contentContainer.style.paddingBottom = Inset;
        }

        internal static void CompactCard(VisualElement element)
        {
            Card(element);
            element.style.marginTop = 8;
            element.style.paddingTop = element.style.paddingBottom = 8;
            element.style.paddingLeft = element.style.paddingRight = Gap;
        }

        internal static Label Metric(VisualElement parent, string title, string name)
        {
            var card = new VisualElement();
            Card(card);
            card.style.marginTop = 0;
            card.style.flexGrow = 1; card.style.flexBasis = 0;
            if (parent.childCount > 0) card.style.marginLeft = Gap;
            card.Add(new Label(title));
            var number = new Label("0") { name = name,
                style = { fontSize = 23, unityFontStyleAndWeight = FontStyle.Bold, marginTop = 4 } };
            card.Add(number);
            parent.Add(card);
            return number;
        }

        internal static void Primary(Button button, bool highlighted = true)
        {
            if (!highlighted)
            {
                // Remove only the overrides applied here, restoring the current Editor theme.
                var style = button.style;
                style.backgroundColor = style.color = StyleKeyword.Null;
                style.height = style.paddingLeft = style.paddingRight = StyleKeyword.Null;
                style.borderTopWidth = style.borderBottomWidth = style.borderLeftWidth = style.borderRightWidth = StyleKeyword.Null;
                style.borderTopLeftRadius = style.borderTopRightRadius = style.borderBottomLeftRadius = style.borderBottomRightRadius = StyleKeyword.Null;
                return;
            }
            button.style.backgroundColor = new Color(0.17f, 0.39f, 0.66f);
            button.style.color = Color.white;
            button.style.height = 28;
            button.style.paddingLeft = button.style.paddingRight = 12;
            button.style.borderTopWidth = button.style.borderBottomWidth = button.style.borderLeftWidth = button.style.borderRightWidth = 0;
            button.style.borderTopLeftRadius = button.style.borderTopRightRadius = button.style.borderBottomLeftRadius = button.style.borderBottomRightRadius = 4;
        }

        internal static Label Heading(string text) => new Label(text) { style = { fontSize = 13, unityFontStyleAndWeight = FontStyle.Bold } };

        internal static VisualElement Header(Label title)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center,
                flexWrap = Wrap.Wrap, marginBottom = 8 } };
            title.style.flexGrow = 1;
            row.Add(title);
            return row;
        }

        internal static void Badge(VisualElement element)
        {
            element.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.18f, 0.28f, 0.39f) : new Color(0.81f, 0.88f, 0.96f);
            element.style.color = EditorGUIUtility.isProSkin ? new Color(0.75f, 0.86f, 1f) : new Color(0.14f, 0.28f, 0.46f);
            element.style.paddingLeft = element.style.paddingRight = 8;
            element.style.paddingTop = element.style.paddingBottom = 4;
            element.style.borderTopLeftRadius = element.style.borderTopRightRadius = element.style.borderBottomLeftRadius = element.style.borderBottomRightRadius = 4;
        }

        internal static void Card(VisualElement element)
        {
            element.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.19f, 0.19f, 0.19f) : new Color(0.89f, 0.89f, 0.89f);
            element.style.paddingTop = element.style.paddingBottom = Inset;
            element.style.paddingLeft = element.style.paddingRight = Inset;
            element.style.marginTop = Gap;
            element.style.borderTopLeftRadius = element.style.borderTopRightRadius = element.style.borderBottomLeftRadius = element.style.borderBottomRightRadius = 6;
        }
    }
}
