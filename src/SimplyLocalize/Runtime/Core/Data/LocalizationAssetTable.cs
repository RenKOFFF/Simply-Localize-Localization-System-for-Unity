using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SimplyLocalize
{
    /// <summary>
    /// One registered table of localized object references. Keys are unique within
    /// the table, including rows that have no asset assigned yet.
    /// </summary>
    [CreateAssetMenu(
        fileName = "AssetTable",
        menuName = "SimplyLocalize/Asset Table")]
    public class LocalizationAssetTable : ScriptableObject
    {
        [SerializeField] private List<AssetEntry> _entries = new();

        /// <summary>
        /// Gets an asset by key, cast to T. Returns null if not found or wrong type.
        /// </summary>
        public T Get<T>(string key) where T : Object => Get(key) as T;

        /// <summary>Gets an untyped asset by key. Returns null if not found.</summary>
        public Object Get(string key) => Find(key)?.asset;

        /// <summary>A placeholder with no assigned asset still owns its key.</summary>
        public bool HasKey(string key) => Find(key) != null;

        private AssetEntry Find(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            AssetEntry found = null;
            foreach (var entry in _entries)
            {
                if (entry == null || entry.key != key) continue;
                if (found != null) throw Duplicate(key, name);
                found = entry;
            }
            return found;
        }

        private static InvalidOperationException Duplicate(string key, string path) =>
            new("Duplicate asset key '" + key + "' at " + path + ". Keep one row per key.");

        // One pass for Resources, Addressables and the Editor. Validate excluded rows
        // too, without keeping their asset references in a filtered runtime result.
        internal Dictionary<string, Object> ReadValidated(string path, LocalizationSourceRequest request = null)
        {
            var values = new Dictionary<string, Object>(StringComparer.Ordinal);
            HashSet<string> excluded = null;
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.key))
                    throw new InvalidOperationException($"Empty asset table entry at {path}, row {i + 1}.");
                string key = entry.key;
                if (char.IsWhiteSpace(key[0]) || char.IsWhiteSpace(key[key.Length - 1]) || HasControlCharacter(key))
                    throw new InvalidOperationException($"Invalid asset key at {path}, row {i + 1}. Remove outer whitespace and control characters.");
                bool added = request == null || request.IncludesKey(key) ? values.TryAdd(key, entry.asset)
                    : (excluded ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                if (!added) throw Duplicate(key, path);
            }
            return values;
        }

        private static bool HasControlCharacter(string key)
        {
            for (int i = 0; i < key.Length; i++)
                if (char.IsControl(key[i])) return true;
            return false;
        }

        /// <summary>All keys in this table.</summary>
        public IEnumerable<string> Keys
        {
            get
            {
                for (int i = 0; i < _entries.Count; i++)
                    yield return _entries[i].key;
            }
        }

        /// <summary>
        /// Returns the set of distinct concrete asset types currently stored in this table.
        /// Used by the editor to show per-language content badges.
        /// </summary>
        public HashSet<System.Type> GetContainedTypes()
        {
            var types = new HashSet<System.Type>();

            for (int i = 0; i < _entries.Count; i++)
            {
                var a = _entries[i].asset;
                if (a != null) types.Add(a.GetType());
            }

            return types;
        }

        /// <summary>Number of entries.</summary>
        public int Count => _entries.Count;

        /// <summary>All entries for editor iteration.</summary>
        public IReadOnlyList<AssetEntry> Entries => _entries;

        // ──────────────────────────────────────────────
        //  Editor mutations
        // ──────────────────────────────────────────────

        /// <summary>Sets an asset for a key. Creates entry if missing.</summary>
        public void Set(string key, Object asset)
        {
            LocalizationIdentity.Key(key);
            var entry = Find(key);
            if (entry == null) _entries.Add(new AssetEntry { key = key, asset = asset });
            else entry.asset = asset;
        }

        /// <summary>Removes a key from this table.</summary>
        public void Remove(string key)
        {
            var entry = Find(key);
            if (entry != null) _entries.Remove(entry);
        }

        /// <summary>Renames a key without overwriting an existing key or placeholder.</summary>
        /// <exception cref="InvalidOperationException">The new key is taken or a matching row is ambiguous.</exception>
        public void RenameKey(string oldKey, string newKey)
        {
            if (oldKey == newKey) return;
            var entry = Find(oldKey);
            if (entry == null) return;
            LocalizationIdentity.Key(newKey);
            if (HasKey(newKey)) throw Duplicate(newKey, name);
            entry.key = newKey;
        }

        /// <summary>Sorts entries alphabetically by key.</summary>
        public void Sort()
        {
            _entries.Sort((a, b) => string.Compare(a.key, b.key, StringComparison.Ordinal));
        }

        [Serializable]
        public class AssetEntry
        {
            public string key;
            public Object asset;
        }
    }
}