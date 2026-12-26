using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Tests
{
    internal sealed class GoogleSheetsTests
    {
        private string root, id, key = "Menu/Play";
        private LocalizationProjectConfig config;
        private TranslationTableLibrary.Table table;
        private GoogleSheetBinding binding;
        private GoogleSheetsApi api;
        private HttpClient http;
        private WorksheetServer server;
        private HashSet<int> undo;
        private ProjectNotesTestScope notes;
        private string FileFor(string lang) => root + "/Resources/SimplyLocalize/Translations/" + lang + "/Common.json";
        private void SetText(string lang, string text) => File.WriteAllText(FileFor(lang), new JObject {
            ["translations"] = new JObject { [key] = text } }.ToString());

        [SetUp] public void SetUp()
        {
            root = "Assets/SheetSync_" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(root);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            config = LocalizationProjectAuthoring.Create(new[] { "en", "ru" }, "en", "en", root + "/Project.asset", false);
            notes = new ProjectNotesTestScope(config);
            id = config.Sets[0].AddEntry(key).Id;
            EditorUtility.SetDirty(config); AssetDatabase.SaveAssetIfDirty(config);
            SetText("en", "Play"); SetText("ru", "Играть");
            table = new TranslationTableLibrary(config, config.MainChannelId).Tables.Single();
            binding = new GoogleSheetBinding(config, config.MainChannelId, table);
            binding.Link(new GoogleWorksheet("https://docs.google.com/spreadsheets/d/test_" + Guid.NewGuid().ToString("N") + "/edit#gid=17"));
            server = new WorksheetServer(); http = new HttpClient(server); api = new GoogleSheetsApi(new GoogleSheetsGrant { AccessToken = "test-token" }, http);
            undo = Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Select(r => r.GetInstanceID()).ToHashSet();
        }
        [TearDown] public void TearDown()
        {
            http?.Dispose();
            if (undo != null)
                foreach (var r in Resources.FindObjectsOfTypeAll<LocalizationProjectUndo>().Where(r => !undo.Contains(r.GetInstanceID()))) r.Dispose();
            if (binding != null && File.Exists(binding.Path)) File.Delete(binding.Path);
            notes?.Dispose(); AssetDatabase.DeleteAsset(root);
        }
        private GoogleSheetSync Preview() => GoogleSheetSync.Preview(config, config.MainChannelId, table, binding, api, default).GetAwaiter().GetResult();
        private static void Apply(GoogleSheetSync plan) => plan.Apply(default).GetAwaiter().GetResult();

        private sealed class SheetsHost : EditorWindow { }

        [Test] public void ToolsCanUnlinkAndRebindWithoutModifyingTranslations()
        {
            string original = File.ReadAllText(FileFor("en"));
            string url = binding.Target.Url;
            var host = ScriptableObject.CreateInstance<SheetsHost>();
            try
            {
                host.ShowUtility();
                using var tools = new ProjectToolsView(config);
                host.rootVisualElement.Add(tools);
                var google = tools.Q<GoogleSheetsView>("googleSheets");
                Assert.That(google.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(tools.Q("csvTools").style.display.value, Is.EqualTo(DisplayStyle.None));
                var mode = tools.Q<PopupField<string>>("sheetUpdateMode");
                Assert.That(mode.value, Is.EqualTo("Off"));
                mode.index = 1; Assert.That(config.SheetUpdates, Is.EqualTo(SheetUpdateMode.Background));
                var warning = tools.Q<HelpBox>("sheetStartupWarning");
                Assert.That(warning.style.display.value, Is.EqualTo(DisplayStyle.None));
                mode.index = 2; Assert.That(config.SheetUpdates, Is.EqualTo(SheetUpdateMode.WaitAtStartup));
                Assert.That(warning.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                mode.index = 0; Assert.That(config.SheetUpdates, Is.EqualTo(SheetUpdateMode.Off));
                Assert.That(warning.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(tools.Q<Foldout>("worksheetLink"), Is.Null);
                var field = tools.Q<TextField>("sheetsUrl");
                Assert.That(field.value, Is.EqualTo(binding.Target.Document + "#gid=17"));
                void Click(string name)
                {
                    var button = tools.Q<Button>(name);
                    using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
                }
                Click("sheetsUnlink");
                Assert.That(File.Exists(binding.Path), Is.False);
                Assert.That(tools.Q<Button>("sheetsUnlink").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(tools.Q<ToolbarMenu>("sheetsUrlCopy").style.display.value, Is.EqualTo(DisplayStyle.None));
                field.value = url.Replace("edit#", "edit?gid=0#");
                Assert.That(tools.Q<Button>("sheetsLink").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Click("sheetsLink");
                Assert.That(tools.Q<Button>("sheetsUnlink").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(tools.Q<ToolbarMenu>("sheetsUrlCopy").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(new GoogleSheetBinding(config, config.MainChannelId, table).Target.Url, Is.EqualTo(url));
                Assert.That(File.ReadAllText(FileFor("en")), Is.EqualTo(original));
                Assert.That(server.Writes, Is.Zero);
            }
            finally { host.Close(); }
        }

        [Test] public void WorkingWorksheetHighlightsOneNextActionAndNeverDisconnect()
        {
            var sheets = new GoogleSheetsView(config, config.MainChannelId, table.SetId, null);
            var account = sheets.Q<Button>("sheetsConnect");
            var compare = sheets.Q<Button>("sheetsPreview");
            var apply = sheets.Q<Button>("sheetsApply");
            var reference = new Button();
            LocalizationEditorStyle.Primary(reference);
            void ExpectPrimary(Button expected)
            {
                foreach (var button in new[] { account, compare, apply, sheets.Q<Button>("sheetsLink") })
                    Assert.That(button.style.backgroundColor == reference.style.backgroundColor, Is.EqualTo(button == expected), button.name);
            }

            sheets.RefreshSyncActions(false);
            ExpectPrimary(account);
            sheets.RefreshSyncActions(true);
            Assert.That(account.text, Does.Contain("Disconnect"));
            ExpectPrimary(compare);
            sheets.ShowPreview(Preview());
            sheets.RefreshSyncActions(true);
            ExpectPrimary(apply);
            sheets.RefreshSyncActions(false);
            ExpectPrimary(account);
        }

        [Test] public void SheetsPreviewSelectsAChangeAndHidesEmptyReviewAfterSync()
        {
            var host = ScriptableObject.CreateInstance<SheetsHost>();
            try
            {
                host.ShowUtility();
                using var tools = new ProjectToolsView(config);
                host.rootVisualElement.Add(tools);
                var sheets = tools.Q<GoogleSheetsView>();
                var list = sheets.Q<ListView>("sheetsChanges");
                var detail = sheets.Q("sheetsDetail");
                var first = Preview();
                sheets.ShowPreview(first);
                Assert.That(list.selectedIndex, Is.Zero);
                Assert.That(list.itemsSource.Count, Is.EqualTo(first.Merge.Changes.Count));
                Assert.That(detail.Query<Label>().ToList().Select(l => l.text), Does.Contain("Play").And.Contain("Играть"));
                Apply(first);
                sheets.ShowPreview(Preview());
                Assert.That(list.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(detail.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(sheets.Q<Label>("sheetsStatus").text, Does.Contain("Up to date"));
                SetText("en", "<b>Start</b>"); server.Set(1, 2, "Begin"); server.Set(1, 3, "Начать");
                var conflict = Preview(); sheets.ShowPreview(conflict);
                var selected = (SheetDifference)list.selectedItem;
                Assert.That(selected.Conflict, Is.True);
                var values = detail.Query<Label>().ToList();
                Assert.That(values.Single(l => l.text == "<b>Start</b>").enableRichText, Is.False);
                Assert.That(values.Any(l => l.text == "Begin"), Is.True);
                var button = detail.Query<Button>().ToList().Single(b => b.text == "Use worksheet version");
                using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
                Assert.That(selected.Choice, Is.EqualTo(SheetChoice.Sheet));
                Assert.That(sheets.Q<Label>("sheetsSummary").text, Does.Contain("2 to receive").And.Not.Contain("conflict"));
                Assert.That(File.ReadAllText(FileFor("en")), Does.Contain("<b>Start</b>"));
            }
            finally { host.Close(); }
        }

        [Test] public void MissingSyncedLanguageHeaderAndStaleLocalEditCannotClearTranslations()
        {
            Apply(Preview());
            server.Set(0, 3, "notes");
            Assert.Throws<FormatException>(() => Preview());
            server.Set(0, 3, "ru"); server.Set(1, 3, "Remote");
            var plan = Preview(); SetText("en", "New local edit");
            Assert.Throws<InvalidOperationException>(() => Apply(plan));
            Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Играть"));
            Assert.That(server.Text(1, 2), Is.EqualTo("Play"));
        }

        [Test] public void EmptyWorksheetThenBidirectionalMergeRenameConflictAndNoOp()
        {
            var first = Preview();
            Assert.That(first.Grid.Setup.Single(), Does.Contain("EntryId")); Assert.That(server.Writes, Is.Zero);
            Apply(first); Assert.That(server.Text(1, 0), Is.EqualTo(id)); Assert.That(server.Text(1, 3), Is.EqualTo("Играть"));
            binding = new GoogleSheetBinding(config, config.MainChannelId, table);
            SetText("en", "=Start"); server.Set(1, 3, "Начать"); server.Set(1, 1, "Menu/Start");
            var next = Preview(); Assert.That(next.Merge.Changes.Count, Is.EqualTo(3));
            Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Играть")); Assert.That(server.Text(1, 2), Is.EqualTo("Play"));
            Apply(next); key = "Menu/Start";
            Assert.That(config.Sets[0].Entries.Single().Id, Is.EqualTo(id));
            Assert.That(config.Sets[0].Entries.Single().Key, Is.EqualTo(key));
            Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Начать")); Assert.That(server.Text(1, 2), Is.EqualTo("=Start"));
            SetText("en", "Local"); server.Set(1, 2, "Remote");
            var conflict = Preview(); var change = conflict.Merge.Changes.Single(); Assert.That(change.Conflict, Is.True);
            Assert.Throws<InvalidOperationException>(() => Apply(conflict)); Assert.That(server.Text(1, 2), Is.EqualTo("Remote"));
            change.Choice = SheetChoice.Unity; Apply(conflict);
            int writes = server.Writes; var again = Preview(); Assert.That(again.Merge.Changes, Is.Empty); Apply(again);
            Assert.That(server.Writes, Is.EqualTo(writes)); Assert.That(server.Text(1, 2), Is.EqualTo("Local"));
        }

        [Test] public void BlankIdsAndReorderedRowsPreserveIdentityAndUnmanagedColumns()
        {
            server.Set(0, 0, "Key"); server.Set(0, 1, "notes"); server.Set(0, 2, "EntryId"); server.Set(0, 3, "en"); server.Set(0, 4, "ru");
            server.Set(1, 0, "New"); server.Set(1, 1, "translator's note"); server.Set(1, 3, "New value");
            server.Set(2, 0, key); server.Set(2, 3, "Play"); server.Set(2, 4, "Играть");
            var plan = Preview(); Assert.That(plan.Grid.Setup.Count, Is.EqualTo(2)); Apply(plan);
            var newId = server.Text(1, 2); Assert.That(config.Sets[0].Entries.Single(e => e.Key == "New").Id, Is.EqualTo(newId));
            Assert.That(server.Text(2, 2), Is.EqualTo(id)); Assert.That(server.Text(1, 1), Is.EqualTo("translator's note"));
            server.SwapRows(1, 2); Assert.That(Preview().Merge.Changes, Is.Empty);
            server.Set(2, 4, "Новое"); Apply(Preview()); Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Новое"));
            server.Set(2, 2, Guid.NewGuid().ToString("N")); Assert.Throws<FormatException>(() => Preview());
        }

        [Test] public void StalePreviewAndLostWriteResponseCanBeRetried()
        {
            Apply(Preview()); SetText("en", "Local");
            var stale = Preview(); server.Set(1, 3, "Remote");
            Assert.Throws<InvalidOperationException>(() => Apply(stale));
            var retry = Preview(); server.LoseNextResponse = true;
            Assert.Throws<IOException>(() => Apply(retry));
            Assert.That(server.Text(1, 2), Is.EqualTo("Local"));
            Assert.That(File.ReadAllText(FileFor("ru")), Does.Not.Contain("Remote"));
            Apply(Preview()); Assert.That(Preview().Merge.Changes, Is.Empty);
            Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Remote"));
        }

        [Test] public void RemovingARowIsPreviewedAndConcurrentEditRequiresAChoice()
        {
            Apply(Preview()); server.RemoveRow(1); SetText("ru", "Local edit");
            var plan = Preview(); var difference = plan.Merge.Changes.Single();
            Assert.That(difference.Column, Is.Null); Assert.That(difference.Choice, Is.EqualTo(SheetChoice.Unresolved));
            difference.Choice = SheetChoice.Sheet; Apply(plan);
            Assert.That(config.Sets[0].Entries, Is.Empty); Assert.That(Preview().Merge.Changes, Is.Empty);
        }

        [Test] public void PullTargetsOnlyBoundTableAndRejectsFormulas()
        {
            using (var edit = new LocalizationProjectEdit(config, table.SetId))
            {
                edit.CreateTextSource(table.SetId, "en", root + "/Resources/Menu/en/Hints.json");
                edit.Commit();
            }
            string sibling = root + "/Resources/Menu/en/Hints.json";
            string original = File.ReadAllText(sibling);
            Apply(Preview()); server.Set(1, 2, "Updated"); Apply(Preview());
            Assert.That(File.ReadAllText(sibling), Is.EqualTo(original));
            server.Cells(1)[2]["userEnteredValue"] = new JObject { ["formulaValue"] = "=1+2" };
            Assert.Throws<FormatException>(() => Preview());
        }

        [Test] public void ReleaseAccessExplainsSameFileAndDirectTab()
        {
            var host = ScriptableObject.CreateInstance<SheetsHost>();
            try
            {
                host.ShowUtility();
                var view = new PlayerSheetSettingsView(config, config.MainChannelId);
                host.rootVisualElement.Add(view);
                view.Select(table);
                Assert.That(view.Q("publishingOptions").style.display.value, Is.EqualTo(DisplayStyle.None));
                var menu = view.Q<ToolbarMenu>("releaseActions").menu;
                var field = view.Q<TextField>("playerSheetUrl");
                menu.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == "Use working worksheet").Execute();
                Assert.That(field.value, Is.EqualTo(binding.Target.Document + "#gid=17"));
                Assert.That(new GoogleSheetBinding(config, config.MainChannelId, table, release: true).Target, Is.Null);
                Assert.That(view.Q<Label>("releaseSharing").text, Does.Contain("already").Or.Contain("immediately"));
                Assert.IsFalse(view.Q<Button>("sheetsPublish").enabledSelf);
                field.value = field.value.Replace("#gid=17", "#gid=18");
                Assert.That(view.Q<Label>("releaseSharing").text, Does.Contain("Both tabs"));
                field.value = "https://docs.google.com/spreadsheets/d/separate/edit#gid=17";
                Assert.That(view.Q<Label>("releaseSharing").text, Is.Empty);
            }
            finally { host.Close(); }
        }

        [Test] public void ReleaseLinkSwitchesBetweenPublishedCsvAndEditableTab()
        {
            const string csv = "https://docs.google.com/spreadsheets/d/e/test/pub?gid=1849636313&single=true&output=csv";
            const string tab = "https://docs.google.com/spreadsheets/d/separate/edit#gid=1849636313";
            string response = $"EntryId,Key,en,ru\n{id},{key},Play,Играть";
            var host = ScriptableObject.CreateInstance<SheetsHost>();
            GoogleSheetBinding Release() => new GoogleSheetBinding(config, config.MainChannelId, table, release: true);
            try
            {
                host.ShowUtility();
                var view = new PlayerSheetSettingsView(config, config.MainChannelId, (u, w, t) => Task.FromResult(response));
                host.rootVisualElement.Add(view); view.Select(table);
                var field = view.Q<TextField>("playerSheetUrl");
                var options = view.Q("publishingOptions");
                var publish = view.Q<Button>("sheetsPublish");
                void Check() => view.Check().GetAwaiter().GetResult();
                void Configure()
                {
                    var button = view.Q<Button>("configurePublishing");
                    using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
                    Assert.That(options.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                }

                field.value = binding.Target.Url; Check();
                Assert.That(Release().Target.Url, Is.EqualTo(binding.Target.Url));
                field.value = csv;
                string valid = response; response = "invalid"; Check();
                Assert.That(view.Q<Label>("playerSheetStatus").text, Does.Not.Contain("https://"));
                Assert.That(Release().Target.Url, Is.EqualTo(binding.Target.Url));
                Assert.That(config.PlayerSheets.Single().Url, Is.EqualTo(PlayerSheetLink.CsvUrl(binding.Target.Url)));
                response = valid; Check();
                Assert.That(Release().Target, Is.Null);
                Assert.That(config.PlayerSheets.Single().Url, Is.EqualTo(PlayerSheetLink.CsvUrl(csv)));
                view.Select(table);
                Assert.That(field.value, Is.EqualTo("e/test#gid=1849636313"));
                field.Focus();
                Assert.That(field.value, Is.EqualTo("e/test#gid=1849636313"));
                Assert.That(field.label, Is.EqualTo("Release CSV"));
                Assert.That(view.Q<ToolbarMenu>("playerSheetUrlCopy").enabledSelf, Is.True);
                Assert.That(options.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(publish.style.display.value, Is.EqualTo(DisplayStyle.None));

                Configure();
                var writer = view.Q<TextField>("publishingUrl"); writer.value = binding.Target.Url; Check();
                Assert.That(view.Q<Label>("playerSheetStatus").text, Does.Contain("1849636313").And.Contain("17"));
                Assert.That(Release().Target, Is.Null);
                writer.value = tab; Check();
                Assert.That(Release().Target.Url, Is.EqualTo(tab));
                Assert.That(config.PlayerSheets.Single().Url, Is.EqualTo(PlayerSheetLink.CsvUrl(csv)));
                view.Select(table); Check();
                Assert.That(options.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(publish.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(Release().Target.Url, Is.EqualTo(tab));

                field.value = binding.Target.Url; Check();
                Assert.That(Release().Target.Url, Is.EqualTo(binding.Target.Url));
                Assert.That(config.PlayerSheets.Single().Url, Is.EqualTo(PlayerSheetLink.CsvUrl(binding.Target.Url)));
                Assert.That(server.Writes, Is.Zero);
            }
            finally
            {
                host.Close();
                var release = Release();
                if (release.Target != null) release.Unlink();
            }
        }

        [Test] public void PublishAfterSyncReadsCurrentBindingsInTheSameView()
        {
            var release = new GoogleSheetBinding(config, config.MainChannelId, table, release: true);
            release.Link(new GoogleWorksheet("another#gid=17"));
            try
            {
                var view = new PlayerSheetSettingsView(config, config.MainChannelId);
                view.Select(table);
                Apply(Preview()); // The working tab saves its baseline through a separate binding instance.
                SetText("ru", "Новое значение");
                view.Preview(api, default).GetAwaiter().GetResult();
                Assert.That(view.Q<ListView>("releaseChanges").itemsSource.Count, Is.EqualTo(1));
                Assert.That(view.Q<Label>("releaseChangeDetail").text, Does.Contain("Играть").And.Contain("Новое значение"));
                var address = view.Q<TextField>("playerSheetUrl");
                Assert.That(address.value, Is.EqualTo("another#gid=17"));
                Assert.That(address.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }
            finally { release.Unlink(); }
        }

        private sealed class ShortLinkHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
            {
                Assert.That(req.Headers.Authorization, Is.Null);
                var result = new HttpResponseMessage(HttpStatusCode.Redirect);
                result.Headers.Location = new Uri("https://docs.google.com/spreadsheets/d/e/test/pub?output=csv");
                return Task.FromResult(result);
            }
        }

        [Test] public void ResolvesShortUrlBeforeCheckingOrSavingTheRelease()
        {
            using var redirects = new HttpClient(new ShortLinkHandler());
            var target = GoogleWorksheet.Resolve("https://short.example/test#gid=17", null, "Battle", null, default, redirects).GetAwaiter().GetResult();
            Assert.That(target.DownloadUrl, Is.EqualTo("https://docs.google.com/spreadsheets/d/e/test/pub?output=csv&single=true&gid=17"));
            var tab = GoogleWorksheet.Resolve("gid=12", binding.Target.Url, "Battle", null, default).GetAwaiter().GetResult();
            Assert.That(tab.Document, Is.EqualTo(binding.Target.Document));
            Assert.That(tab.Gid, Is.EqualTo(12));
        }

        [Test] public void FileIdAloneLooksUpTheSelectedTableByName()
        {
            var address = GoogleWorksheet.Resolve("some-file", null, "Battle's items", api, default).GetAwaiter().GetResult();
            Assert.That(address.DownloadUrl, Is.EqualTo("https://docs.google.com/spreadsheets/d/some-file/export?format=csv&gid=42"));
            Assert.That(server.Writes, Is.Zero);
        }

        [Test] public void CreateReleaseFileAndAddTabReuseTheDocument()
        {
            var first = api.CreateRelease("Release", "Battle", default).GetAwaiter().GetResult();
            Assert.That(first.Document, Is.EqualTo("new-release")); Assert.That(first.Gid, Is.EqualTo(17));
            var next = api.AddReleaseTab(first, "Items", default).GetAwaiter().GetResult();
            Assert.That(next.Document, Is.EqualTo(first.Document)); Assert.That(next.Gid, Is.EqualTo(21));
        }

        [Test] public void PublicationPreviewsOnlySelectedReleaseChangesAndRejectsStaleData()
        {
            var release = new GoogleSheetBinding(config, config.MainChannelId, table, release: true);
            release.Link(binding.Target);
            GoogleSheetPublication Review() => GoogleSheetPublication.Preview(config, config.MainChannelId, table,
                binding, release, api, default).GetAwaiter().GetResult();
            try
            {
                Assert.Throws<InvalidOperationException>(() => Review());
                binding.Unlink();
                var first = Review();
                Assert.That(first.Diff.Changes.Single().Key, Is.EqualTo(key));
                Assert.That(server.Writes, Is.Zero);
                first.Apply(default).GetAwaiter().GetResult();
                server.Set(1, 2, "Old"); server.Set(1, 3, "Прежде");
                var stale = Review();
                server.Set(1, 3, "Правка");
                Assert.Throws<InvalidOperationException>(() => stale.Apply(default).GetAwaiter().GetResult());
                var next = Review();
                var view = new PlayerSheetSettingsView(config, config.MainChannelId);
                view.Select(table); view.ShowPublication(next);
                Assert.That(view.Q<ListView>("releaseChanges").itemsSource.Count, Is.EqualTo(2));
                Assert.That(view.Q<Label>("releaseChangeDetail").text, Does.Contain("Old").And.Contain("Play"));
                Assert.That(view.Q<Button>("releaseApply").text, Does.Contain("(2)"));
                next.Diff.Changes.Single(d => d.Column == "ru").Choice = SheetChoice.Sheet;
                next.Apply(default).GetAwaiter().GetResult();
                Assert.That(server.Text(1, 2), Is.EqualTo("Play"));
                Assert.That(server.Text(1, 3), Is.EqualTo("Правка"));
                Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Играть"));
                Assert.That(Review().Diff.Changes.Count, Is.EqualTo(1));
            }
            finally { release.Unlink(); }
        }

        private TranslationTableLibrary AddHints()
        {
            using var edit = new LocalizationProjectEdit(config, table.SetId);
            edit.CreateTextSource(table.SetId, "en", root + "/Resources/Menu/en/Hints.json");
            string hint = edit.Draft.Sets.Single().AddEntry("Hint").Id;
            edit.SetTranslation(hint, "en", "Try again", "Menu/en/Hints");
            edit.Commit();
            return new TranslationTableLibrary(config, config.MainChannelId);
        }

        [Test] public void OverviewCountsKeysOnceAndOpensIndividualSettingsWithoutNetworkAccess()
        {
            var library = AddHints();
            var batch = new GoogleSheetBatch(config, config.MainChannelId, library.Tables);
            batch.CountKeys(library);
            Assert.That(batch.Rows.Count, Is.EqualTo(2));
            Assert.That(batch.Rows.All(r => r.Keys == 1), Is.True);
            var host = ScriptableObject.CreateInstance<SheetsHost>();
            try
            {
                host.ShowUtility();
                var view = new GoogleSheetsView(config, config.MainChannelId, table.SetId, null);
                host.rootVisualElement.Add(view);
                var picker = view.Q<PopupField<TranslationTableLibrary.Table>>("sheetsTable");
                Assert.That(picker.value.Path, Is.EqualTo("All tables"));
                Assert.That(view.Q("allWorksheets"), Is.Not.Null);
                picker.value = picker.choices.Single(t => t.Pattern == table.Pattern);
                Assert.That(view.Q<TextField>("sheetsUrl").value, Is.EqualTo(binding.Target.Document + "#gid=17"));
                picker.index = 0;
                Assert.That(view.Q("allWorksheets"), Is.Not.Null);
                Assert.That(view.Q("sheetsUrl"), Is.Null);
                Assert.That(server.Reads, Is.Zero);
            }
            finally { host.Close(); }
        }

        [Test] public void BatchReadsWorkbookOnceAndCanSyncReadyTableBeforeResolvingSiblingConflict()
        {
            Apply(Preview());
            var library = AddHints();
            var hints = library.Tables.Single(t => t.Pattern != table.Pattern);
            var second = new GoogleSheetBinding(config, config.MainChannelId, hints);
            second.Link(new GoogleWorksheet(binding.Target.Url.Replace("gid=17", "gid=18")));
            using var other = new WorksheetServer();
            server.OtherTabs.Add(18, other);
            try
            {
                SetText("ru", "Local"); server.Set(1, 3, "Remote");
                server.Reads = 0;
                var batch = new GoogleSheetBatch(config, config.MainChannelId, library.Tables);
                batch.Preview(false, api, default).GetAwaiter().GetResult();
                Assert.That(server.Reads, Is.EqualTo(1));
                var common = batch.Rows.Single(r => r.Table != hints);
                Assert.That(common.Conflicts, Is.EqualTo(1));
                Assert.That(common.CanSelect, Is.False);
                var ready = batch.Rows.Single(r => r.Table == hints);
                Assert.That(ready.Selected, Is.True, ready.Error);
                batch.Apply(default).GetAwaiter().GetResult();
                Assert.That(ready.Applied, Is.True, ready.Error);
                Assert.That(other.Text(1, 2), Is.EqualTo("Try again"));
                Assert.That(server.Text(1, 3), Is.EqualTo("Remote"));
                Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Local"));
                common.Choose(common.Changes.Single(), SheetChoice.Sheet);
                Assert.That(common.Selected, Is.True);
                batch.Apply(default).GetAwaiter().GetResult();
                Assert.That(common.Applied, Is.True, common.Error);
                Assert.That(File.ReadAllText(FileFor("ru")), Does.Contain("Remote"));
            }
            finally { new GoogleSheetBinding(config, config.MainChannelId, hints).Unlink(); }
        }

        [Test] public void BatchPreviewKeepsConflictChoicesWhenFoldingAndAppliesOnlyCheckedTables()
        {
            Apply(Preview());
            var library = AddHints();
            var hints = library.Tables.Single(t => t.Pattern != table.Pattern);
            var second = new GoogleSheetBinding(config, config.MainChannelId, hints);
            second.Link(new GoogleWorksheet(binding.Target.Url.Replace("gid=17", "gid=18")));
            using var other = new WorksheetServer();
            server.OtherTabs.Add(18, other);
            var host = ScriptableObject.CreateInstance<SheetsHost>();
            try
            {
                SetText("ru", "Local"); server.Set(1, 3, "Remote");
                string common = library.Tables.Single(t => t != hints).Path;
                var view = new GoogleSheetBatchView(config, config.MainChannelId, library, library.Tables, () => api,
                    null, null, _ => { }, null);
                host.ShowUtility(); host.rootVisualElement.Add(view); view.Overview();
                void Click(string name)
                {
                    var button = view.Q<Button>(name);
                    Assert.That(button, Is.Not.Null, name);
                    using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
                }
                Click("batchCompare");
                Assert.That(view.Q<Button>("batchApply").text, Is.EqualTo("Apply sync (1)"));
                Click("expand-" + common); Click("expand-" + common); Click("useUnity");
                Click("expand-" + hints.Path);
                Assert.That(view.Q<Button>("batchApply").text, Is.EqualTo("Apply sync (2)"));
                view.Q<Toggle>("select-" + hints.Path).value = false;
                Click("batchApply");
                Assert.That(server.Text(1, 3), Is.EqualTo("Local"));
                Assert.That(other.Cells(0), Is.Empty);
            }
            finally
            {
                host.Close();
                new GoogleSheetBinding(config, config.MainChannelId, hints).Unlink();
            }
        }

        [Test] public void BatchPublicationSkipsDirectAndCsvSourcesAndRechecksWorkingChanges()
        {
            Apply(Preview());
            var release = new GoogleSheetBinding(config, config.MainChannelId, table, true);
            var target = new GoogleWorksheet(binding.Target.Url.Replace("gid=17", "gid=18"));
            using var other = new WorksheetServer();
            server.OtherTabs.Add(18, other);
            GoogleSheetBatch Review()
            {
                var plan = new GoogleSheetBatch(config, config.MainChannelId, new[] { table });
                plan.Preview(true, api, default).GetAwaiter().GetResult();
                return plan;
            }
            try
            {
                release.Link(binding.Target);
                Assert.That(Review().Rows.Single().CanSelect, Is.False);
                release.Unlink();
                config.PlayerSheets = new() { new PlayerSheetLink { Channel = config.MainChannelId, Set = table.SetId,
                    Url = PlayerSheetLink.CsvUrl(target.Url), Columns = table.Addresses.Select(a =>
                        new PlayerSheetLink.Column { Language = a.Key, Address = a.Value }).ToArray() } };
                Assert.That(Review().Rows.Single().ReleaseStatus, Is.EqualTo("CSV only"));
                release.Link(target);
                var first = Review(); first.Apply(default).GetAwaiter().GetResult();
                Assert.That(first.Rows.Single().Applied, Is.True, first.Rows.Single().Error);
                other.Set(1, 2, "Old"); other.Set(1, 3, "Earlier");
                var stale = Review();
                int originalWrites = server.Writes;
                server.Set(1, 3, "Incoming");
                stale.Apply(default).GetAwaiter().GetResult();
                Assert.That(stale.Rows.Single().Error, Does.Contain("working worksheet"));
                Assert.That(server.Writes, Is.EqualTo(originalWrites));
                Assert.That(Review().Rows.Single().SyncFirst, Is.True);
                server.Set(1, 3, "Играть");
                var batch = Review();
                var row = batch.Rows.Single();
                row.Choose(row.Changes.Single(d => d.Column == "ru"), SheetChoice.Sheet);
                Assert.That(row.SelectedCount, Is.EqualTo(1));
                batch.Apply(default).GetAwaiter().GetResult();
                Assert.That(other.Text(1, 2), Is.EqualTo("Play"));
                Assert.That(other.Text(1, 3), Is.EqualTo("Earlier"));
            }
            finally { release.Unlink(); }
        }

        // In-memory responses for the Sheets v4 requests used by the editor.
        private sealed class WorksheetServer : HttpMessageHandler
        {
            private readonly JArray rows = new();
            internal int Writes, Reads;
            internal readonly Dictionary<int, WorksheetServer> OtherTabs = new();
            private WorksheetServer Tab(int gid) => gid == 17 ? this : OtherTabs[gid];
            internal bool LoseNextResponse;
            internal JArray Cells(int r)
            {
                while (r >= rows.Count) rows.Add(new JObject { ["values"] = new JArray() });
                return (JArray)rows[r]["values"];
            }
            internal void Set(int r, int c, string value)
            {
                var cells = Cells(r); while (c >= cells.Count) cells.Add(new JObject());
                cells[c] = new JObject { ["userEnteredValue"] = new JObject { ["stringValue"] = value } };
            }
            internal string Text(int r, int c) => (string)Cells(r)[c]["userEnteredValue"]?["stringValue"];
            internal void SwapRows(int a, int b) { var old = rows[a].DeepClone(); rows[a] = rows[b].DeepClone(); rows[b] = old; }
            internal void RemoveRow(int r) => rows.RemoveAt(r);
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            {
                Assert.That(req.Headers.Authorization.Parameter, Is.EqualTo("test-token"));
                var body = GoogleSheetsApi.Parse(await req.Content.ReadAsStringAsync());
                JObject response = new();
                if (req.RequestUri.AbsolutePath == "/v4/spreadsheets")
                {
                    Assert.That((string)body["properties"]["title"], Is.EqualTo("Release"));
                    Assert.That((string)body["sheets"][0]["properties"]["title"], Is.EqualTo("Battle"));
                    response = new JObject { ["spreadsheetId"] = "new-release",
                        ["sheets"] = new JArray(new JObject { ["properties"] = new JObject { ["sheetId"] = 17 } }) };
                }
                else if (body["requests"]?[0]?["addSheet"] != null)
                {
                    Assert.That(req.RequestUri.AbsolutePath, Is.EqualTo("/v4/spreadsheets/new-release:batchUpdate"));
                    Assert.That((string)body["requests"][0]["addSheet"]["properties"]["title"], Is.EqualTo("Items"));
                    response["replies"] = new JArray(new JObject { ["addSheet"] = new JObject { ["properties"] = new JObject { ["sheetId"] = 21 } } });
                }
                else if (body["dataFilters"]?[0]?["a1Range"] != null)
                {
                    Assert.That((string)body["dataFilters"][0]["a1Range"], Is.EqualTo("'Battle''s items'!A1"));
                    response["sheets"] = new JArray(new JObject { ["properties"] = new JObject { ["sheetId"] = 42, ["title"] = "Battle's items" } });
                }
                else if (req.RequestUri.AbsolutePath.EndsWith(":getByDataFilter"))
                {
                    Reads++;
                    // Return the tabs in reverse order to catch routing by response position.
                    response["sheets"] = new JArray(body["dataFilters"].Reverse().Select(filter =>
                    {
                        int gid = (int)filter["gridRange"]["sheetId"];
                        return new JObject { ["properties"] = new JObject { ["sheetId"] = gid, ["title"] = "Text",
                            ["gridProperties"] = new JObject { ["rowCount"] = 100, ["columnCount"] = 26 } },
                            ["data"] = new JArray(new JObject { ["rowData"] = Tab(gid).rows.DeepClone() }) };
                    }));
                }
                else
                {
                    Assert.That(req.RequestUri.AbsolutePath, Does.EndWith(":batchUpdate"));
                    foreach (var item in body["requests"])
                    {
                        var update = item["updateCells"]; var start = update["start"];
                        var tab = Tab((int)start["sheetId"]); Assert.That((string)update["fields"], Is.EqualTo("userEnteredValue"));
                        int i = (int)start["rowIndex"];
                        foreach (var data in update["rows"])
                        {
                            int j = (int)start["columnIndex"];
                            foreach (var cell in data["values"]) { tab.Set(i, j, ""); tab.Cells(i)[j++] = cell.DeepClone(); }
                            i++;
                        }
                    }
                    Writes++;
                    if (LoseNextResponse) { LoseNextResponse = false; return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") }; }
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response.ToString()) };
            }
        }
    }
}
