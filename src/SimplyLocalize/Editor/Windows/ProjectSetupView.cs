using System;
using System.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Project-model setup view shared by the main window and Editor integrations.</summary>
    public sealed class ProjectSetupView : ScrollView
    {
        public ProjectSetupView(EditorWindow owner, Action<LocalizationProjectConfig> configured)
            : this(owner, configured, null) { }

        internal ProjectSetupView(EditorWindow owner, Action<LocalizationProjectConfig> configured, Func<LocalizationProjectConfig, bool> selectExisting)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (configured == null) throw new ArgumentNullException(nameof(configured));
            name = "projectSetup";
            LocalizationEditorStyle.Page(this);
            var heading = new Label("Set up localization"); heading.style.fontSize = 18;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold; heading.style.marginBottom = 6; Add(heading);
            Add(new Label("Setup creates the Main channel and a Common text table for each language.")
                { style = { whiteSpace = WhiteSpace.Normal } });
            var languages = new SetupLanguagePicker(owner); Add(languages);
            var message = new HelpBox("", HelpBoxMessageType.Error) { name = "setupMessage" }; message.style.display = DisplayStyle.None;
            var create = new Button(() =>
            {
                try
                {
                    var result = LocalizationProjectAuthoring.Configure(languages.Selected.Select(l => l.Code), languages.DefaultCode, languages.FallbackCode,
                        languages.Selected.ToDictionary(l => l.Code, l => l.NativeName));
                    if (result.Change != null) LocalizationProjectUndo.Record(result.Change, "Set up localization");
                    configured(result.Config);
                }
                catch (Exception error) { message.text = error.Message; message.style.display = DisplayStyle.Flex; }
            }) { name = "createConfig", text = "Create localization" };
            languages.Changed += () => create.SetEnabled(languages.Selected.Count > 0);
            create.SetEnabled(languages.Selected.Count > 0);
            LocalizationEditorStyle.Primary(create);
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap,
                alignItems = Align.Center, marginTop = 12, marginBottom = 12 } };
            actions.Add(create);
            actions.Add(new Label(LocalizationProjectAuthoring.ConfigAssetPath)
                { tooltip = "Project configuration path", style = { whiteSpace = WhiteSpace.Normal, marginLeft = 8 } });
            Add(actions);
            var existing = ProjectSettingsView.ConfigPicker(null, config =>
            {
                if (config == null) return false;
                if (selectExisting != null) return selectExisting(config);
                configured(config); return true;
            }, error => { message.text = error; message.style.display = DisplayStyle.Flex; });
            Add(existing);
            Add(message);
        }
    }
}
