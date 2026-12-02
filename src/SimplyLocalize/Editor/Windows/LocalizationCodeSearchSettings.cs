using System;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace SimplyLocalize.Editor.Windows
{
    [FilePath("ProjectSettings/SimplyLocalizeCodeSearch.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class LocalizationCodeSearchSettings : ScriptableSingleton<LocalizationCodeSearchSettings>
    {
        [SerializeField] private string methods = "";
        internal string Methods => methods;

        internal static string[] Parse(string input)
        {
            var names = input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            foreach (string name in names)
                if (!Regex.IsMatch(name, @"^[_\p{L}][_\p{L}\p{Nd}]*(\.[_\p{L}][_\p{L}\p{Nd}]*)*(:[1-9][0-9]*)?$") ||
                    (name.Contains(":") && !int.TryParse(name.Substring(name.IndexOf(':') + 1), out _)))
                    throw new ArgumentException("Enter a method name, optionally followed by its key argument, e.g. GameText.Get or Bind:2. Invalid method: " + name);
            return names;
        }

        internal void Store(string[] names)
        {
            string value = string.Join("\n", names);
            if (value == methods) return;
            methods = value;
            Save(true);
        }
    }
}
