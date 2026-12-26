using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace SimplyLocalize
{
    /// <summary>Optional local Main translations. Changes are picked up by the next runtime initialization.</summary>
    public static partial class LocalizationLanguagePacks
    {
        internal const int MaxFiles = 32;
        internal const int MaxTotalBytes = 8 * 1024 * 1024;
        internal const string Extension = ".slang.json";
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private static readonly object FileChanges = new();

        /// <summary>Null on platforms without a supported file store. Use LocalizationRuntimeOptions.LanguagePackJson there.</summary>
        public static string DirectoryPath
        {
            get
            {
#if UNITY_EDITOR || UNITY_STANDALONE || UNITY_ANDROID || UNITY_IOS || UNITY_WSA || UNITY_WEBGL || UNITY_VISIONOS
                var root = Application.persistentDataPath;
                return string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, "SimplyLocalize", "LanguagePacks");
#else
                return null;
#endif
            }
        }

        /// <summary>Creates the directory if needed. Can be used by a desktop game's Open translations folder button.</summary>
        public static string EnsureDirectory(LocalizationProjectConfig config)
        {
            RequireEnabled(config);
            return PrepareDirectory(DirectoryPath);
        }

        internal static string PrepareDirectory(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new NotSupportedException("No local pack folder. Supply LanguagePackJson at startup.");
            string parent = Path.GetDirectoryName(path);
            RejectLink(parent);
            RejectLink(path);
            Directory.CreateDirectory(path);
            return path;
        }

        private static void RejectLink(string path)
        {
            if ((Directory.Exists(path) || File.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Language pack paths cannot be links.");
        }

        private static void RequireEnabled(LocalizationProjectConfig config)
        {
            if (!config) throw new ArgumentNullException(nameof(config));
            if (!config.EnableLanguagePacks) throw new InvalidOperationException("Enable Language packs in the project's localization settings first.");
        }

        /// <summary>Validate the document and its project bindings, then persist one managed file per language.
        /// Parameter checks run when the referenced set loads. On Web, await FlushAsync before restarting.</summary>
        public static string Install(LocalizationProjectConfig config, string json) => Install(config, json, DirectoryPath);

        /// <summary>Validate, install and confirm persistence. On threaded platforms parse and write off the Unity thread.</summary>
        public static async Task<string> InstallAsync(LocalizationProjectConfig config, string json)
        {
            RequireEnabled(config);
            var directory = DirectoryPath;
            var catalog = new LanguagePackCatalog(config, config.CreateEntryIndex(), null);
#if UNITY_WEBGL && !UNITY_EDITOR
            string language = Save(catalog, json, directory);
#else
            string language = await Task.Run(() => Save(catalog, json, directory));
#endif
            await FlushAsync();
            return language;
        }

        internal static string Install(LocalizationProjectConfig config, string json, string directory)
        {
            RequireEnabled(config);
            return Save(new LanguagePackCatalog(config, config.CreateEntryIndex(), null), json, directory);
        }

        private static string Save(LanguagePackCatalog catalog, string json, string directory)
        {
            var pack = LanguagePackFile.Parse(json);
            catalog.Bind(pack);
            lock (FileChanges)
            {
                string target = ManagedPath(PrepareDirectory(directory), pack.ProjectId, pack.Language);
                RejectLink(target);
                if (File.Exists(target))
                {
                    var old = LanguagePackFile.Parse(ReadFile(target));
                    if (old.ProjectId != pack.ProjectId || old.Language != pack.Language || old.PackId != pack.PackId)
                        throw new InvalidOperationException("A different pack is installed for " + pack.Language + ". Remove it before installing this one.");
                }
                CheckDirectory(catalog, pack, json, directory, target);
                WriteFile(directory, target, json);
            }
            return pack.Language;
        }

        // Check the resulting collection before overwriting a working translation. Manually copied packs count too.
        private static void CheckDirectory(LanguagePackCatalog catalog, LanguagePackFile pack, string json, string directory, string target)
        {
            int count = 1;
            foreach (var file in Discover(directory, Utf8.GetByteCount(json), !File.Exists(target)))
            {
                if (file.name == Path.GetFileName(target)) continue;
                if (++count > MaxFiles) throw new InvalidOperationException("Installation would exceed 32 language packs.");
                LanguagePackFile other;
                try
                {
                    other = LanguagePackFile.Parse(file.read());
                    if (other.Language != pack.Language && other.PackId != pack.PackId) continue;
                    catalog.Bind(other);
                }
                catch (Exception error) when (error is FormatException or DecoderFallbackException) { continue; }
                throw new InvalidOperationException("Remove the conflicting pack for " + other.Language + " (" + other.PackId + ") before installing.");
            }
        }

        private static void WriteFile(string directory, string target, string json)
        {
            string temporary = Path.Combine(directory, ".sl-" + Path.GetRandomFileName());
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, Utf8)) writer.Write(json);
                if (File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        /// <summary>Removes only the managed file created by Install. Manually copied files stay in place.</summary>
        public static bool RemoveInstalled(LocalizationProjectConfig config, string language)
        {
            RequireEnabled(config);
            var directory = DirectoryPath;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return false;
            language = LocalizationLanguageCode.Normalize(language);
            var target = ManagedPath(PrepareDirectory(directory), config.MainChannelId, language);
            lock (FileChanges)
            {
                RejectLink(target);
                if (!File.Exists(target)) return false;
                var existing = LanguagePackFile.Parse(ReadFile(target));
                if (existing.ProjectId != config.MainChannelId || existing.Language != language)
                    throw new InvalidOperationException("The file does not match the installed project and language.");
                File.Delete(target);
                return true;
            }
        }

        private static string ManagedPath(string directory, string project, string language)
        {
            if (!LocalizationIdentity.IsValid(project)) throw new ArgumentException("Invalid project ID.", nameof(project));
            return Path.Combine(directory, "installed-" + project + "-" + language + Extension);
        }

        private static string ReadFile(string path, Action<int> reserve = null)
        {
            RejectLink(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = file.Length;
            if (length > LanguagePackFile.MaxBytes) throw new FormatException("Language pack exceeds 2 MiB.");
            reserve?.Invoke((int)length);
            var bytes = new byte[(int)length];
            for (int offset = 0, read; offset < bytes.Length; offset += read)
            {
                read = file.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
            }
            if (file.ReadByte() != -1) throw new IOException("Language pack changed during reading.");
            return Utf8.GetString(bytes);
        }

        internal static IEnumerable<(string name, Func<string> read)> Discover(string directory, int usedBytes = 0, bool adding = false)
        {
            if (directory == null) yield break;
            PrepareDirectory(directory);
            // Bound enumeration even if the player copies an unrelated large directory here.
            var entries = Directory.EnumerateFiles(directory).Take(257).ToArray();
            if (entries.Length + (adding ? 1 : 0) > 256) throw new IOException("Too many files in the language pack directory.");
            void Reserve(int length)
            {
                usedBytes += length;
                if (usedBytes > MaxTotalBytes) throw new InvalidOperationException("Language packs exceed 8 MiB in total.");
            }
            foreach (var file in entries.Where(p => p.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.Ordinal))
                yield return (Path.GetFileName(file), () => ReadFile(file, Reserve));
        }
    }

    /// <summary>A validated pack active in this runtime. Its language may still be using fallback for some entries.</summary>
    public sealed class LocalizationLanguagePackInfo
    {
        public string PackId { get; }
        public string Language { get; }
        public string DisplayName { get; }
        public string Fallback { get; }
        public bool IsAddition { get; }

        internal LocalizationLanguagePackInfo(LanguagePackFile pack, string displayName)
        {
            PackId = pack.PackId;
            Language = pack.Language;
            DisplayName = displayName;
            Fallback = pack.Fallback;
            IsAddition = pack.IsAddition;
        }
    }
}
