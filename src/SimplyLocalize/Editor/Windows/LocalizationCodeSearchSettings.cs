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
                if (!Regex.IsMatch(name, @"^[_\p{L}][_\p{L}\p{Nd}]*(\.[_\p{L}][_\p{L}\p{Nd}]*)+$"))
                    throw new ArgumentException("Enter a qualified method name, e.g. GameText.Get: " + name);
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
