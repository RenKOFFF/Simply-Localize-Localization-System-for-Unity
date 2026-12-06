using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SimplyLocalize.Editor.Data
{
    internal enum SheetChoice { Unresolved, Unity, Sheet }

    internal sealed class SheetDifference
    {
        internal string Id, Key, Column;
        internal JToken Unity, Sheet;
        internal bool Conflict;
        internal SheetChoice Choice;
        internal string Action => Choice == SheetChoice.Unresolved ? "Conflict" : Choice == SheetChoice.Unity ? "Send" : "Receive";
    }

    // Rows are keyed by stable entry ID. Missing and empty translation cells both display as blank.
    internal sealed class GoogleSheetMerge
    {
        internal readonly List<SheetDifference> Changes = new();
        private readonly JObject local;
        internal GoogleSheetMerge(JObject baseline, JObject unity, JObject sheet)
        {
            local = unity;
            var ids = baseline.Properties().Concat(unity.Properties()).Concat(sheet.Properties())
                .Select(p => p.Name).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal);
            foreach (string id in ids)
            {
                var old = (JObject)baseline[id];
                var left = (JObject)unity[id];
                var right = (JObject)sheet[id];
                if (JToken.DeepEquals(left, right)) continue;
                string key = (string)(left ?? right)["Key"];
                if (left == null || right == null) Compare(id, key, null, old, left, right);
                else
                {
                    var fields = left.Properties().Concat(right.Properties()).Select(p => p.Name).Distinct(StringComparer.Ordinal);
                    foreach (string field in fields) Compare(id, key, field, old?[field], left[field], right[field]);
                }
            }
        }

        private void Compare(string id, string key, string column, JToken old, JToken unity, JToken sheet)
        {
            if (JToken.DeepEquals(unity, sheet)) return;
            var choice = JToken.DeepEquals(unity, old) ? SheetChoice.Sheet :
                JToken.DeepEquals(sheet, old) ? SheetChoice.Unity : SheetChoice.Unresolved;
            Changes.Add(new SheetDifference { Id = id, Key = key, Column = column, Unity = unity, Sheet = sheet,
                Choice = choice, Conflict = choice == SheetChoice.Unresolved });
        }

        internal JObject Result()
        {
            var result = (JObject)local.DeepClone();
            foreach (var change in Changes)
            {
                if (change.Choice == SheetChoice.Unresolved) throw new InvalidOperationException("Choose a version for " + change.Key + " / " + (change.Column ?? "row") + ".");
                if (change.Choice == SheetChoice.Unity) continue;
                var parent = change.Column == null ? result : (JObject)result[change.Id];
                var field = change.Column ?? change.Id;
                if (change.Sheet == null) parent.Remove(field);
                else parent[field] = change.Sheet.DeepClone();
            }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in result.Properties())
                if (!keys.Add((string)row.Value["Key"])) throw new InvalidOperationException("Duplicate merged key: " + row.Value["Key"]);
            return result;
        }
    }
}
