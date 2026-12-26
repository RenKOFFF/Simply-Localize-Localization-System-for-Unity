using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    public sealed partial class ProjectSettingsView
    {
        // Keep the translator's draft across settings changes and Undo without writing it to the project.
        private readonly TemplateDraft draft = new();
        private sealed class TemplateDraft
        {
            internal bool? Open;
            internal bool Advanced, Override;
            internal string Code, DisplayName, Fallback, Target, Sample, PackId;
        }

        private VisualElement LanguagePackCard()
        {
            var card = Card(null);
            card.name = "languagePacks";
            var header = Row();
            header.AddToClassList("pack-header");
            var title = new Foldout { name = "languagePackDetails", text = "Language packs", value = draft.Open ?? config.EnableLanguagePacks };
            var enabled = Check("Load packs in Main", "enableLanguagePacks", config.EnableLanguagePacks, value =>
            {
                draft.Open = value;
                Save(d => d.EnableLanguagePacks = value, "Change language pack loading");
            });
            enabled.tooltip = "Enable before building. Players can install one pack per language across all Main sets. Other channels keep their own translations.";
            header.Add(title);
            header.Add(enabled);
            header.Add(new VisualElement { style = { flexGrow = 1 } });
            card.Add(header);

            var form = new VisualElement { name = "languagePackForm" };
            card.Add(form);
            void Expand(bool open) => form.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            title.RegisterValueChangedCallback(e => { draft.Open = e.newValue; Expand(e.newValue); });
            Expand(title.value);

            var main = config.MainChannel;
            DropdownField Languages(string label, string fieldName, string selected, string hint)
            {
                string Format(string code) => config.Languages.FirstOrDefault(l => l.Code == code)?.DisplayName + " (" + code + ")";
                return new DropdownField(label, main.Languages.ToList(), main.Languages.Contains(selected) ? selected : main.DefaultLanguage, Format, Format)
                    { name = fieldName, tooltip = hint };
            }

            var mode = new DropdownField("Template", new List<string> { "Add language", "Override translations" }, draft.Override ? 1 : 0)
                { name = "languagePackMode", tooltip = "Create a new language or correct individual translations in an existing one." };
            var target = Languages("Target language", "languagePackTarget", draft.Target, "The existing Main language to correct.");
            var code = new TextField("Language code") { name = "languagePackCode", value = draft.Code ?? "", tooltip = "Examples include pl, pt-BR and x-elvish." };
            var displayName = new TextField("Display name") { name = "languagePackDisplayName", value = draft.DisplayName ?? "", tooltip = "The name players see in the language menu." };
            var fallback = Languages("Fallback language", "languagePackFallback", draft.Fallback, "Supplies fonts and missing translations.");
            var sample = Languages("Sample language", "languagePackSample", draft.Sample, "Original text shown to translators. Defaults to the fallback or target language.");
            var id = new TextField("Pack ID") { name = "languagePackId", value = draft.PackId ?? "", tooltip = "Keep this ID when updating a pack. Use 1–64 letters, digits, hyphens or underscores." };

            var fields = Row();
            fields.AddToClassList("pack-fields");
            var choice = Pair(mode, code);
            choice.Add(target);
            var addition = Pair(displayName, fallback);
            fields.RegisterCallback<GeometryChangedEvent>(e => fields.EnableInClassList("compact", e.newRect.width < 700));
            fields.Add(choice);
            fields.Add(addition);
            form.Add(fields);

            var actions = Row();
            actions.AddToClassList("pack-actions");
            var advanced = new Foldout { name = "languagePackAdvanced", text = "Advanced", value = draft.Advanced };
            var extras = Pair(sample, id);
            extras.name = "languagePackOptions";
            extras.style.display = advanced.value ? DisplayStyle.Flex : DisplayStyle.None;
            advanced.RegisterValueChangedCallback(e =>
            {
                draft.Advanced = e.newValue;
                extras.style.display = e.newValue ? DisplayStyle.Flex : DisplayStyle.None;
            });
            actions.Add(advanced);
            var filename = new Label { name = "languagePackFilename", enableRichText = false };
            actions.Add(filename);
            var status = new HelpBox("", HelpBoxMessageType.Info)
                { name = "languagePackStatus", style = { display = DisplayStyle.None } };

            string previousName = string.IsNullOrEmpty(draft.Code) ? "" : LanguageCatalog.Find(draft.Code)?.NativeName ?? "";
            string DefaultId()
            {
                string language = mode.index == 0 ? code.value.Trim().Replace('_', '-') : target.value;
                return language.Length == 0 ? "" : LanguagePackExporter.DefaultId(language);
            }
            string previousId = DefaultId();
            void UpdateFilename()
            {
                filename.text = string.IsNullOrWhiteSpace(id.value) ? "" : EditorDataPath.StorageName(id.value.Trim(), "pack") + LocalizationLanguagePacks.Extension;
                filename.tooltip = filename.text;
            }
            void UpdateTemplate()
            {
                bool add = mode.index == 0;
                target.style.display = add ? DisplayStyle.None : DisplayStyle.Flex;
                code.style.display = addition.style.display = add ? DisplayStyle.Flex : DisplayStyle.None;
                draft.Override = !add;
                string nextId = DefaultId();
                if (string.IsNullOrEmpty(id.value) || id.value == previousId) id.SetValueWithoutNotify(nextId);
                previousId = nextId;
                if (add)
                {
                    string language = code.value.Trim().Replace('_', '-');
                    string next = language.Length == 0 ? "" : LanguageCatalog.Find(language)?.NativeName ?? "";
                    if (string.IsNullOrEmpty(displayName.value) || displayName.value == previousName) displayName.SetValueWithoutNotify(next);
                    previousName = next;
                }
                UpdateFilename();
            }
            void SourceChanged()
            {
                sample.SetValueWithoutNotify(mode.index == 0 ? fallback.value : target.value);
                UpdateTemplate();
            }
            mode.RegisterValueChangedCallback(_ => SourceChanged());
            code.RegisterValueChangedCallback(_ => UpdateTemplate());
            target.RegisterValueChangedCallback(_ => SourceChanged());
            fallback.RegisterValueChangedCallback(_ => SourceChanged());
            id.RegisterValueChangedCallback(_ => UpdateFilename());
            form.RegisterCallback<ChangeEvent<string>>(_ =>
            {
                status.style.display = DisplayStyle.None;
                draft.Code = code.value; draft.DisplayName = displayName.value;
                draft.Fallback = fallback.value; draft.Target = target.value;
                draft.Sample = sample.value; draft.PackId = id.value;
            });
            UpdateTemplate();

            var export = new Button(() =>
            {
                status.style.display = DisplayStyle.None;
                try
                {
                    string packId = id.value.Trim();
                    string json = mode.index == 0
                        ? LanguagePackExporter.ExportNewLanguage(config, code.value, displayName.value, fallback.value, sample.value, packId)
                        : LanguagePackExporter.ExportOverrides(config, target.value, sample.value, packId);
                    string path = EditorUtility.SaveFilePanel("Export language pack template", "", filename.text, "json");
                    if (string.IsNullOrEmpty(path)) return;
                    LanguagePackExporter.Save(path, json);
                    status.messageType = HelpBoxMessageType.Info;
                    status.text = "Saved template to " + path;
                }
                catch (Exception failure)
                {
                    status.messageType = HelpBoxMessageType.Error;
                    status.text = failure.Message;
                }
                status.style.display = DisplayStyle.Flex;
            })
            {
                name = "exportLanguagePack", text = "Export template…",
                tooltip = "Save all Main text entries with their IDs, sample translations and notes. Review notes before sharing."
            };
            LocalizationEditorStyle.Primary(export);
            actions.Add(export);
            form.Add(actions);
            form.Add(extras);
            card.Add(status);

            var folder = LocalizationLanguagePacks.DirectoryPath;
            var open = new Button(() =>
            {
                try { EditorUtility.RevealInFinder(LocalizationLanguagePacks.EnsureDirectory(config)); }
                catch (Exception failure)
                {
                    status.messageType = HelpBoxMessageType.Error;
                    status.text = failure.Message;
                    status.style.display = DisplayStyle.Flex;
                }
            }) { name = "showPackFolder", text = "Show pack folder", tooltip = config.EnableLanguagePacks ? folder : "Enable Load packs in Main first." };
            open.SetEnabled(config.EnableLanguagePacks);
            header.Add(open);
            header.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = folder) { name = "copyPackPath", text = "Copy path", tooltip = folder });
            return card;
        }

        private static VisualElement Pair(VisualElement first, VisualElement second)
        {
            var pair = new VisualElement();
            pair.AddToClassList("pack-pair");
            pair.Add(first);
            pair.Add(second);
            return pair;
        }
    }
}
