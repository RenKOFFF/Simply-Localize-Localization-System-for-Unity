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
                tools.Q<Foldout>("worksheetLink").value = true;
                var field = tools.Q<TextField>("sheetsUrl");
                Assert.That(field.value, Is.EqualTo(url));
                void Click(string name)
                {
                    var button = tools.Q<Button>(name);
                    using var submit = NavigationSubmitEvent.GetPooled(); submit.target = button; button.SendEvent(submit);
                }
                Click("sheetsUnlink");
                Assert.That(File.Exists(binding.Path), Is.False);
                field.value = url.Replace("edit#", "edit?gid=0#");
                Click("sheetsLink");
                Assert.That(new GoogleSheetBinding(config, config.MainChannelId, table).Target.Url, Is.EqualTo(url));
                Assert.That(File.ReadAllText(FileFor("en")), Is.EqualTo(original));
                Assert.That(server.Writes, Is.Zero);
            }
            finally { host.Close(); }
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

        // Emulates only the two Sheets v4 operations sent by the production HTTP client.
        private sealed class WorksheetServer : HttpMessageHandler
        {
            private readonly JArray rows = new();
            internal int Writes;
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
                if (req.RequestUri.AbsolutePath.EndsWith(":getByDataFilter"))
                {
                    Assert.That((int)body["dataFilters"][0]["gridRange"]["sheetId"], Is.EqualTo(17));
                    response["sheets"] = new JArray(new JObject { ["properties"] = new JObject { ["sheetId"] = 17, ["title"] = "Text",
                        ["gridProperties"] = new JObject { ["rowCount"] = 100, ["columnCount"] = 26 } },
                        ["data"] = new JArray(new JObject { ["rowData"] = rows.DeepClone() }) });
                }
                else
                {
                    Assert.That(req.RequestUri.AbsolutePath, Does.EndWith(":batchUpdate"));
                    foreach (var item in body["requests"])
                    {
                        var update = item["updateCells"]; var start = update["start"];
                        Assert.That((int)start["sheetId"], Is.EqualTo(17)); Assert.That((string)update["fields"], Is.EqualTo("userEnteredValue"));
                        int i = (int)start["rowIndex"];
                        foreach (var data in update["rows"])
                        {
                            int j = (int)start["columnIndex"];
                            foreach (var cell in data["values"]) { Set(i, j, ""); Cells(i)[j++] = cell.DeepClone(); }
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
