using System;
using System.Threading;
using NUnit.Framework;
using SimplyLocalize.Integrations;

namespace SimplyLocalize.Tests
{
    public class AddressableTableProviderTests
    {
        private static LocalizationSourceReference Source(LocalizationSourceKind kind) =>
            new LocalizationSourceReference(AddressableTableProvider.Id, "test-table", kind);

        [Test]
        public void DefaultRegistryAndCopyLoadWholeTables()
        {
            var registry = new LocalizationSourceRegistry();
            foreach (var current in new[] { registry, registry.Copy() })
            {
                var capabilities = current.GetCapabilities(Source(LocalizationSourceKind.AssetTable));
                Assert.AreEqual(LocalizationLoadUnit.Table, capabilities.LoadUnit);
                Assert.IsTrue(capabilities.LoadsDirectDependencies);
                Assert.IsFalse(capabilities.CanCancelUnderlyingLoad);
            }
        }

        [Test]
        public void ExplicitlyEmptyRegistryStaysEmpty()
        {
            var registry = new LocalizationSourceRegistry(false);
            Assert.Throws<InvalidOperationException>(() => registry.GetCapabilities(Source(LocalizationSourceKind.AssetTable)));
        }

        [TestCase(LocalizationSourceKind.TextTable)]
        [TestCase(LocalizationSourceKind.Appearance)]
        public void SupportsTextAndAppearance(LocalizationSourceKind kind)
        {
            var capabilities = new AddressableTableProvider().GetCapabilities(kind);
            Assert.AreEqual(kind == LocalizationSourceKind.TextTable ? LocalizationLoadUnit.Table : LocalizationLoadUnit.Asset, capabilities.LoadUnit);
            Assert.AreEqual(kind == LocalizationSourceKind.Appearance, capabilities.LoadsDirectDependencies);
        }

        [TestCase(LocalizationSourceKind.TextTable)]
        [TestCase(LocalizationSourceKind.AssetTable)]
        [TestCase(LocalizationSourceKind.Appearance)]
        public void PreCancelledLoadDoesNotContactCatalog(LocalizationSourceKind kind)
        {
            var request = new LocalizationSourceRequest(Source(kind), "en");
            var load = new AddressableTableProvider().LoadAsync(request, new CancellationToken(true));
            Assert.IsTrue(load.IsCanceled);
        }
    }
}
