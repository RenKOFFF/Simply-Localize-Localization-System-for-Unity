using System;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor.Windows;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace SimplyLocalize.Tests
{
    public class SourceCatalogTests
    {
        private LocalizationProjectConfig config;

        [TearDown] public void Cleanup() { if (config) Object.DestroyImmediate(config); }

        private void CreateCatalog()
        {
            string[] codes = "en de fr es pl pt it ru ko ja zh ar cs nl fi sv da nb uk el tr th hi vi ro hu et lv lt id".Split(' ');
            config = LocalizationProjectConfig.Create(codes);
            for (int i = 0; i < 40; i++)
            {
                var set = i == 0 ? config.Sets[0] : config.AddSet("Chapter " + i);
                config.MainChannel.IncludeSet(set.Id);
                set.AddEntry("Title");
                foreach (string code in codes)
                    set.SetSources(code, Enumerable.Range(0, 10).Select(n => new LocalizationSourceReference(
                        "catalog", code + "/Part-" + i + "/Source-" + n, LocalizationSourceKind.TextTable)).ToArray());
            }
        }

        [Test, Category("Performance")]
        public void MeasureSourceCatalog()
        {
            CreateCatalog();
            for (int i = 0; i < 5; i++)
            {
                var timer = Stopwatch.StartNew();
                var view = ProjectSettingsView.ForSources(config, config.MainChannelId, config.Sets[0].Id, null, _ => { });
                double create = timer.Elapsed.TotalMilliseconds;
                int rows = view.Query<Foldout>("sourceDetails").ToList().Count;
                Assert.AreEqual(24, rows);
                StringAssert.Contains("24 of 300", view.Q<Button>("moreSources").text);
                Assert.IsNull(view.Q<Button>("disconnectSource"), "Collapsed controls must be lazy.");
                TestContext.WriteLine(FormattableString.Invariant(
                    $"SOURCES sample={i} open_ms={create:F3} rows={rows}"));
            }
        }
    }
}
