using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Tests
{
    public class RuntimeTableTests
    {
        private LocalizationProjectConfig config;

        [SetUp]
        public void Setup()
        {
            config = LocalizationProjectConfig.Create(new[] { "en", "de" });
            config.Sets[0].AddEntry("line");
            foreach (var language in config.Languages)
                config.Sets[0].SetSources(language.Code, new LocalizationSourceReference("resources", language.Code, LocalizationSourceKind.TextTable));
        }

        [TearDown] public void Cleanup() => Object.DestroyImmediate(config);

        private class Provider : ILocalizationSourceProvider
        {
            internal readonly Dictionary<string, TaskCompletionSource<LocalizationSourceLease>> Waiting = new();
            internal int Released;
            public LocalizationProviderCapabilities GetCapabilities(LocalizationSourceKind kind) => new(LocalizationLoadUnit.Table, false, false);
            public Task<LocalizationSourceLease> LoadAsync(LocalizationSourceRequest request, CancellationToken token)
            {
                var completion = new TaskCompletionSource<LocalizationSourceLease>();
                Waiting.Add(request.Language, completion);
                return completion.Task;
            }
            internal void Complete(string language)
            {
                var data = LocalizationSourceData.FromText(new Dictionary<string, string> { ["line"] = language });
                Waiting[language].SetResult(new LocalizationSourceLease(data, () => { Released++; return Task.CompletedTask; }));
            }
        }
        private sealed class Bundled : Provider, IBundledTableProvider { }

        private LocalizationRuntime Create(Provider provider)
        {
            var registry = new LocalizationSourceRegistry(false);
            registry.Register("resources", provider);
            return new LocalizationRuntime(config, registry);
        }

        [Test] public void FastFallbackCannotWinAgainstSlowerRequestedLanguage()
        {
            var provider = new Bundled();
            using var runtime = Create(provider);
            var task = runtime.InitializeAsync("de");
            Assert.AreEqual(2, provider.Waiting.Count);
            provider.Complete("en");
            Assert.IsFalse(runtime.IsInitialized);
            provider.Complete("de");
            Assert.IsTrue(task.IsCompletedSuccessfully);
            Assert.AreEqual("de", runtime.Get("line"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RejectedPairWaitsForLateResultAndReleasesEverySuccess(bool cancel)
        {
            var provider = new Bundled();
            using var runtime = Create(provider);
            using var cancellation = new CancellationTokenSource();
            var task = runtime.InitializeAsync("de", cancellation.Token);
            if (cancel)
            {
                provider.Complete("de");
                cancellation.Cancel();
            }
            else provider.Waiting["de"].SetException(new FormatException("bad table"));
            Assert.IsFalse(task.IsCompleted);
            provider.Complete("en");
            Assert.IsTrue(cancel ? task.IsCanceled : task.Exception?.GetBaseException() is FormatException);
            Assert.IsFalse(runtime.IsInitialized);
            Assert.AreEqual(cancel ? 2 : 1, provider.Released);
        }

        [Test] public void ReplacingResourcesWithCustomProviderPreservesSequentialLoads()
        {
            var provider = new Provider();
            using var runtime = Create(provider);
            var task = runtime.InitializeAsync("de");
            CollectionAssert.AreEqual(new[] { "de" }, provider.Waiting.Keys);
            provider.Complete("de");
            provider.Complete("en");
            Assert.IsTrue(task.IsCompletedSuccessfully);
        }

        [UnityTest] public IEnumerator LargeTableKeepsEscapesAndLimitsEvenForUnselectedKeys()
        {
            var text = new TextAsset("{\"translations\":{\"line\":\"x\\n\\u0410y\\\"z\\\\\",\"other\":\"" + new string('a', 40000) + "\"}}");
            try
            {
                var table = new LocalizationSourceReference("resources", "book", LocalizationSourceKind.TextTable);
                var selected = new[] { "line", "absent" };
                var request = new LocalizationSourceRequest(table, "en", selected);
                var decoded = ResourcesLocalizationSourceProvider.DecodeAsync(text, request, "book", default);
                while (!decoded.IsCompleted) yield return null;
                var data = decoded.GetAwaiter().GetResult();
                Assert.AreEqual(2, data.SourceEntryCount);
                Assert.AreEqual(1, data.Text.Count);
                Assert.AreEqual("x\nАy\"z\\", data.Text["line"]);
                Assert.AreEqual("line".Length + data.Text["line"].Length, data.TextCharacters);
                var limited = new LocalizationSourceRequest(table, "en", selected, new LocalizationRuntimeOptions { MaxTextCharacters = 100 });
                var rejected = ResourcesLocalizationSourceProvider.DecodeAsync(text, limited, "book", default);
                while (!rejected.IsCompleted) yield return null;
                Assert.IsInstanceOf<InvalidOperationException>(rejected.Exception?.GetBaseException());
            }
            finally { Object.DestroyImmediate(text); }
        }

        [TestCase(null, false)]
        [TestCase("00000000000000000000000000000000", false)]
        [TestCase("abcdef0123456789abcdef0123456789", true)]
        [TestCase("abcdef0123456789abcdef012345678A", false)]
        [TestCase("abcdef0123456789abcdef012345678g", false)]
        [TestCase("abcdef0123456789abcdef012345678", false)]
        public void IdMustBeCanonicalAndNonEmpty(string id, bool valid) => Assert.AreEqual(valid, LocalizationIdentity.IsValid(id));
    }
}
