using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Components;
using SimplyLocalize.Editor.Data;
using UnityEditor;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor
{
    [CustomEditor(typeof(LocalizedContentSetScope))]
    public sealed class LocalizedContentSetScopeEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            void Refresh()
            {
                root.Clear();
                var config = EditorProjectSelection.Config;
                if (config == null)
                {
                    root.Add(new HelpBox(EditorProjectSelection.Message, HelpBoxMessageType.Warning));
                    return;
                }
                serializedObject.Update();
                var channelId = serializedObject.FindProperty("_channelId");
                var setId = serializedObject.FindProperty("_setId");
                string currentChannel = channelId.stringValue;
                var channel = config.Channels.FirstOrDefault(c => c.Id == currentChannel);
                if (string.IsNullOrEmpty(currentChannel)) channel = config.MainChannel;
                string ChannelName(string id) => string.IsNullOrEmpty(id) ? config.MainChannel.Name + " (default)"
                    : config.Channels.FirstOrDefault(c => c.Id == id)?.Name ?? "Unavailable channel";
                root.Add(Selector("Channel", config.Channels.Select(c => c.Id), currentChannel, ChannelName, id =>
                {
                    channelId.stringValue = id;
                    var next = string.IsNullOrEmpty(id) ? config.MainChannel : config.Channels.First(c => c.Id == id);
                    if (!next.SetIds.Contains(setId.stringValue)) setId.stringValue = "";
                    serializedObject.ApplyModifiedProperties();
                    Refresh();
                }));
                string SetName(string id) => string.IsNullOrEmpty(id) ? "None"
                    : channel != null && channel.SetIds.Contains(id) ? config.Sets.First(s => s.Id == id).Name : "Unavailable set";
                var sets = Selector("Content set", channel?.SetIds ?? Array.Empty<string>(), setId.stringValue, SetName, id =>
                {
                    setId.stringValue = id;
                    serializedObject.ApplyModifiedProperties();
                });
                sets.SetEnabled(channel != null);
                root.Add(sets);
                root.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            }
            root.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Refresh();
                Undo.undoRedoPerformed += Refresh;
                EditorApplication.projectChanged += Refresh;
            });
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                Undo.undoRedoPerformed -= Refresh;
                EditorApplication.projectChanged -= Refresh;
            });
            Refresh();
            return root;
        }

        private static DropdownField Selector(string label, IEnumerable<string> ids, string value,
            Func<string, string> format, Action<string> select)
        {
            var choices = new List<string> { "" };
            choices.AddRange(ids);
            if (!string.IsNullOrEmpty(value) && !choices.Contains(value)) choices.Add(value);
            var field = new DropdownField(label, choices, value ?? "", format, format);
            field.RegisterValueChangedCallback(e => select(e.newValue));
            return field;
        }
    }
}
