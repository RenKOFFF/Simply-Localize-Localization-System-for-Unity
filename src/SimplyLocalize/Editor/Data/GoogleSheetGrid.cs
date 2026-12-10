using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SimplyLocalize.Editor.Data
{
    internal sealed class GoogleWorksheet
    {
        internal readonly string Document;
        internal readonly int Gid;
        internal GoogleWorksheet(string url)
        {
            var address = WorksheetAddress.Parse(url);
            if (address.Published) throw new FormatException("Use an editable tab link for publishing.");
            Document = address.Document;
            Gid = address.Gid ?? throw new FormatException("Copy the tab link including gid.");
        }
        internal string Url => "https://docs.google.com/spreadsheets/d/" + Document + "/edit#gid=" + Gid;
        private static readonly HttpClient RedirectClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(8) };

        internal static async Task<WorksheetAddress> Resolve(string input, string current, string tableName,
            GoogleSheetsApi session, CancellationToken token, HttpClient redirects = null)
        {
            string value = input.Trim();
            // Resolve redirects only when applying a link in the editor. Player downloads go directly to Google.
            if (!value.Contains("://") && value.Split('/')[0].Contains(".")) value = "https://" + value;
            for (int i = 0; Uri.TryCreate(value, UriKind.Absolute, out var from) && from.Host.Length > 0 && from.Host != "docs.google.com"; i++)
            {
                if (i == 5 || from.Scheme != "https" || !from.IsDefaultPort || from.UserInfo.Length != 0
                    || from.HostNameType != UriHostNameType.Dns || !from.Host.Contains(".") || from.IsLoopback)
                    throw new FormatException("Use an HTTPS link to a Google Sheets tab.");
                using var request = new HttpRequestMessage(HttpMethod.Get, from);
                using var response = await (redirects ?? RedirectClient).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                int code = (int)response.StatusCode;
                var location = response.Headers.Location;
                if (code < 300 || code >= 400 || location == null || !Uri.TryCreate(from, location, out var next))
                    throw new FormatException("This link does not redirect to Google Sheets. Copy the tab link.");
                value = next.AbsoluteUri + (next.Fragment.Length == 0 ? from.Fragment : "");
            }
            var address = WorksheetAddress.Parse(value, current);
            if (address.Gid.HasValue || address.Published) return address;
            if (!string.IsNullOrEmpty(current))
            {
                var old = WorksheetAddress.Parse(current);
                if (old.Document == address.Document && old.Published == address.Published && old.Gid.HasValue)
                    return WorksheetAddress.Parse(value + (value.Contains("#") ? "&" : "#") + "gid=" + old.Gid.Value, current);
            }
            if (session == null) throw new FormatException("Copy the tab link including gid, or connect Google to find the tab by name.");
            int gid = await session.FindTab(address.Document, tableName, token);
            return WorksheetAddress.Parse(address.DocumentUrl + (address.IsCsv ? "/export" : "/edit") + "#gid=" + gid);
        }

        internal static string Hash(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
    }

    internal sealed class GoogleSheetGrid
    {
        internal readonly JObject Rows = new();
        internal readonly List<string> Setup = new();
        internal readonly JObject Snapshot;
        internal readonly string Title;
        private readonly GoogleWorksheet target;
        private readonly List<string> fields;
        private readonly Dictionary<string, int> columns = new(StringComparer.Ordinal), indices = new(StringComparer.Ordinal);
        private readonly JArray data;
        private readonly int height, width;
        private static readonly JArray EmptyCells = new();

        internal GoogleSheetGrid(GoogleWorksheet target, JObject response, IEnumerable<string> languages, JObject local, JObject baseline)
        {
            this.target = target;
            fields = new[] { "EntryId", "Key" }.Concat(languages).ToList();
            var tab = (JObject)((JArray)response["sheets"])?.SingleOrDefault(s => (int?)s["properties"]?["sheetId"] == target.Gid);
            var props = tab?["properties"];
            if (props == null || (int?)props["sheetId"] != target.Gid || props["gridProperties"] == null)
                throw new FormatException("The selected worksheet is missing or is not a grid.");
            Title = (string)props["title"];
            height = (int)props["gridProperties"]["rowCount"];
            width = (int)props["gridProperties"]["columnCount"];
            data = (JArray)tab["data"]?.FirstOrDefault()?["rowData"] ?? new JArray();
            Snapshot = tab;
            bool empty = !data.Any(row => (row["values"] as JArray)?.Any(cell => cell["userEnteredValue"]?.HasValues == true) == true);
            if (empty)
            {
                foreach (string field in fields) columns.Add(field, columns.Count);
                Setup.Add("Create header: " + string.Join(", ", fields));
            }
            else
            {
                var header = Cells(0);
                for (int c = 0; c < header.Count; c++)
                {
                    var name = (string)header[c]["userEnteredValue"]?["stringValue"];
                    if (name == null || !fields.Contains(name)) continue;
                    if (columns.ContainsKey(name)) throw new FormatException("Duplicate worksheet column: " + name);
                    columns.Add(name, c);
                }
                if (!columns.ContainsKey("EntryId") || !columns.ContainsKey("Key"))
                    throw new FormatException("Use an empty worksheet or add the EntryId and Key headers in row 1.");
                int next = header.Count;
                // An unnamed column below the header may already contain translator notes.
                foreach (var row in data) next = Math.Max(next, (row["values"] as JArray)?.Count ?? 0);
                foreach (string field in fields.Where(f => !columns.ContainsKey(f)))
                {
                    if (baseline.Properties().Any(p => p.Value[field] != null))
                        throw new FormatException("The previously synchronized column '" + field + "' is missing. Restore its header before syncing.");
                    columns.Add(field, next++); Setup.Add("Add language column: " + field);
                }
            }

            var byKey = local.Properties().ToDictionary(p => (string)p.Value["Key"], p => p.Name, StringComparer.Ordinal);
            var sheetKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int r = 1; r < data.Count; r++)
            {
                string key = Read(r, "Key"), id = Read(r, "EntryId");
                if (key.Length == 0 && id.Length == 0 && fields.Skip(2).All(f => Read(r, f).Length == 0)) continue;
                if (key.Length == 0 || !sheetKeys.Add(key)) throw new FormatException("Empty or duplicate Key in worksheet row " + (r + 1));
                if (id.Length == 0)
                {
                    if (!byKey.TryGetValue(key, out id)) id = GoogleWorksheet.Hash(target.Url + "\n" + key).Substring(0, 32);
                    Setup.Add("Fill EntryId · " + key + " · " + id);
                }
                else if (!Guid.TryParseExact(id, "N", out var guid) || guid == Guid.Empty || guid.ToString("N") != id)
                    throw new FormatException("Invalid EntryId in worksheet row " + (r + 1) + ". Leave it blank for a new key.");
                if (byKey.TryGetValue(key, out var existingId) && existingId != id)
                    throw new FormatException("Key '" + key + "' already has another EntryId in Unity. Restore its ID before syncing.");
                if (indices.ContainsKey(id)) throw new FormatException("Duplicate EntryId in worksheet row " + (r + 1));
                var entry = new JObject { ["Key"] = key };
                foreach (string field in fields.Skip(2))
                {
                    string value = Read(r, field);
                    if (value.Length > 0) entry[field] = value;
                }
                indices.Add(id, r);
                Rows.Add(id, entry);
            }
        }

        private JArray Cells(int row) => row < data.Count ? data[row]["values"] as JArray ?? EmptyCells : EmptyCells;
        private string Read(int row, string field)
        {
            var cells = Cells(row); int col = columns[field];
            var value = col < cells.Count ? cells[col]["userEnteredValue"] : null;
            if (value == null || !value.HasValues) return "";
            if (value["stringValue"]?.Type == JTokenType.String) return (string)value["stringValue"];
            throw new FormatException("Use plain text in worksheet row " + (row + 1) + ", column " + field + ". Formulas and typed numbers are not translations.");
        }

        internal JArray Writes(JObject result)
        {
            var requests = new JArray();
            int lastRow = 0, lastColumn = 0;
            int previousRow = -1, previousColumn = -1;
            JArray adjacentCells = null;
            void Write(int row, string field, string after)
            {
                if (Read(row, field) == after) return;
                int col = columns[field];
                lastRow = Math.Max(lastRow, row + 1); lastColumn = Math.Max(lastColumn, col + 1);
                var cell = new JObject();
                if (after.Length > 0) cell["userEnteredValue"] = new JObject { ["stringValue"] = after };
                if (previousRow != row || previousColumn + 1 != col)
                {
                    adjacentCells = new JArray();
                    requests.Add(new JObject { ["updateCells"] = new JObject {
                        ["start"] = new JObject { ["sheetId"] = target.Gid, ["rowIndex"] = row, ["columnIndex"] = col },
                        ["rows"] = new JArray(new JObject { ["values"] = adjacentCells }), ["fields"] = "userEnteredValue" } });
                }
                adjacentCells.Add(cell);
                previousRow = row; previousColumn = col;
            }
            var ordered = fields.OrderBy(f => columns[f]).ToArray();
            foreach (string field in ordered) Write(0, field, field);
            int next = Math.Max(data.Count, 1);
            foreach (string id in indices.Keys.Concat(result.Properties().Select(p => p.Name)).Distinct(StringComparer.Ordinal))
            {
                var row = result[id]; int index = indices.TryGetValue(id, out var existing) ? existing : next++;
                foreach (string field in ordered)
                    Write(index, field, row == null ? "" : field == "EntryId" ? id : (string)row[field] ?? "");
            }
            void Grow(string dimension, int count)
            {
                if (count > 0) requests.AddFirst(new JObject { ["appendDimension"] = new JObject {
                    ["sheetId"] = target.Gid, ["dimension"] = dimension, ["length"] = count } });
            }
            Grow("ROWS", lastRow - height); Grow("COLUMNS", lastColumn - width);
            return requests;
        }
    }
}
