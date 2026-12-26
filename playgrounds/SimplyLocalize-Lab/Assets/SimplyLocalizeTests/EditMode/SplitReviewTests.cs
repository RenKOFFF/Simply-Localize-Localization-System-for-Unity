using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Utilities;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Tests
{
    public sealed class SplitReviewTests
    {
        private string folder, from, to, entry;
        private LocalizationProjectConfig config;

        [SetUp] public void Setup()
        {
            folder = "Assets/SLSplit_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            config = LocalizationProjectConfig.Create(new[] { "en" });
            from = config.Sets.Single().Id;
            entry = config.Sets.Single().AddEntry("split_title").Id;
            to = config.AddSet("Chapter").Id;
            config.MainChannel.IncludeSet(to);
            AssetDatabase.CreateAsset(config, folder + "/Config.asset");
            using var edit = new LocalizationProjectEdit(config, from, to);
            foreach (string set in new[] { from, to }) edit.CreateTextSource(set, "en", folder + "/Resources/" + set + "/en.json");
            edit.SetTranslation(entry, "en", "Title");
            edit.Commit();
        }

        [TearDown] public void Cleanup()
        {
            if (folder != null && AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
        }

        private sealed class InlineProgress : IProgress<string>
        {
            internal Action<string> Update;
            public void Report(string message) => Update(message);
        }

        [Test] public void BothScannersUseTheSameSnapshotAndOnlyConfirmedSymbolsAreSuggested()
        {
            string path = folder + "/Fixture.txt";
            File.WriteAllText(path, @"using SimplyLocalize;
static class CallSite {
    public static void Render(string key) {
        Localization.Get(""split_title""); Other.Get(""split_title"");
        Localization.HasKey(""split_title"");
        Localization.Get(key);
#if NEVER_DEFINED
        Localization.Get(""split_title"");
#endif
    }
}
static class Other { public static string Get(string key) => key; }");
            var group = new ProjectCodeAnalysis.Group
            {
                files = new[] { path }, defines = Array.Empty<string>(),
                references = CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                    .Single(a => a.name == typeof(SplitReviewTests).Assembly.GetName().Name).allReferences
            };
            var code = new SetCodeReview(config, from, to, new HashSet<string> { "split_title" }, new[] { group });
            code.Scan(default, new InlineProgress { Update = step =>
            {
                if (step.StartsWith("Checking calls")) File.WriteAllText(path, "// changed after capture");
            } });
            Assert.IsNull(code.Notice, code.Notice);
            CollectionAssert.AreEqual(new[] { 4, 5 }, code.Suggestions.Select(r => r.line));
            Assert.That(code.Suggestions.All(r => r.after.Contains(to) && !r.selected), Is.True);
            CollectionAssert.AreEquivalent(new[] { 4, 6, 8 }, code.Manual.Select(h => h.Line));
            Assert.Throws<IOException>(() => code.ValidateFiles(default));
        }

        [UnityTest] public IEnumerator DeferredReviewRejectsNewFilesAndChangedBindingsBeforeApplying()
        {
            config.MainChannel.SetDefaultSet(to); // Exercise the manual-only route.
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
            string prefab = folder + "/Original.prefab";
            var go = new GameObject("Original");
            try { PrefabUtility.SaveAsPrefabAsset(go, prefab); }
            finally { Object.DestroyImmediate(go); }
            var original = File.ReadAllBytes(prefab);
            using var split = new TextSetSplit(config, from, to, new[] { entry }, deferReview: true);
            Assert.Throws<InvalidOperationException>(() => split.Apply());
            int thread = Thread.CurrentThread.ManagedThreadId;
            var workers = new HashSet<int>();
            var review = split.ReviewAsync(default, new InlineProgress { Update = _ => workers.Add(Thread.CurrentThread.ManagedThreadId) });
            yield return Await(review);
            Assert.That(workers, Is.Not.Empty);
            CollectionAssert.DoesNotContain(workers, thread);
            Assert.That(split.BackupDescription, Is.Not.Empty);

            foreach (string extra in new[] { folder + "/Added.cs", folder + "/Added.prefab" })
            {
                File.WriteAllText(extra, "");
                try { Assert.Throws<IOException>(() => split.Apply()); }
                finally { File.Delete(extra); }
            }
            File.AppendAllText(prefab, "\n");
            try { Assert.Throws<IOException>(() => split.Apply()); }
            finally { File.WriteAllBytes(prefab, original); }
            Assert.IsTrue(config.Sets.Single(s => s.Id == from).Entries.Any(e => e.Id == entry));
            var apply = split.ApplyAsync(default);
            yield return Await(apply);
            Assert.IsTrue(apply.Result);
            Assert.IsTrue(config.Sets.Single(s => s.Id == to).Entries.Any(e => e.Id == entry));
        }

        [UnityTest] public IEnumerator ClosingTheWindowCancelsItsReviewAndReleasesTheDraft()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var window = ScriptableObject.CreateInstance<SplitTextWindow>();
            FieldInfo Field(string name) => typeof(SplitTextWindow).GetField(name, flags);
            CancellationTokenSource request;
            try
            {
                Field("config").SetValue(window, config);
                Field("from").SetValue(window, from);
                ((HashSet<string>)Field("selection").GetValue(window)).Add(entry);
                window.ShowUtility();
                Field("to").SetValue(window, to);
                typeof(SplitTextWindow).GetMethod("Review", flags).Invoke(window, null);
                request = (CancellationTokenSource)Field("pending").GetValue(window);
                Assert.That(request, Is.Not.Null);
            }
            finally { window.Close(); }
            yield return null;
            Assert.IsTrue(request.IsCancellationRequested);
            Assert.That(Field("preview").GetValue(window), Is.Null);
            Assert.IsTrue(config.Sets.Single(s => s.Id == from).Entries.Any(e => e.Id == entry));
        }

        private static IEnumerator Await(Task task)
        {
            float deadline = Time.realtimeSinceStartup + 60;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
    }
}
