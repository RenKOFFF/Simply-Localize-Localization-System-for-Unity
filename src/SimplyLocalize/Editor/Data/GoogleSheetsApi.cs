using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SimplyLocalize.Editor.Data
{
    internal sealed class GoogleSheetsApi
    {
        private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });
        private readonly HttpClient http;
        private readonly GoogleSheetsGrant grant;
        private readonly Action credentialsChanged;
        private readonly SemaphoreSlim refreshLock = new(1, 1);
        private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
        internal GoogleSheetsApi(GoogleSheetsGrant grant, HttpClient http = null, Action credentialsChanged = null)
        {
            this.grant = grant;
            this.http = http ?? Client;
            this.credentialsChanged = credentialsChanged;
        }

        internal Task<JObject> Read(GoogleWorksheet target, CancellationToken ct) => Read(new[] { target }, ct);

        internal Task<JObject> Read(IReadOnlyList<GoogleWorksheet> tabs, CancellationToken ct)
        {
            var target = tabs[0];
            if (tabs.Any(t => t.Document != target.Document)) throw new ArgumentException("Select tabs from one spreadsheet.");
            var filters = tabs.Select(t => t.Gid).Distinct().Select(id => new JObject { ["gridRange"] = new JObject { ["sheetId"] = id } });
            return Post(target, "getByDataFilter?fields=sheets(properties(sheetId,title,gridProperties),data(rowData(values(userEnteredValue))))",
                new JObject { ["dataFilters"] = new JArray(filters), ["includeGridData"] = true }, ct);
        }

        internal Task<JObject> Write(GoogleWorksheet target, JArray requests, CancellationToken ct) =>
            Post(target, "batchUpdate", new JObject { ["requests"] = requests }, ct);

        internal async Task<int> FindTab(string document, string title, CancellationToken ct)
        {
            var filter = new JObject { ["a1Range"] = "'" + title.Replace("'", "''") + "'!A1" };
            var result = await Post("/" + document + ":getByDataFilter?fields=sheets(properties(sheetId,title))",
                new JObject { ["dataFilters"] = new JArray(filter) }, ct);
            var sheet = result["sheets"]?.Children().SingleOrDefault(s => (string)s["properties"]?["title"] == title);
            return (int?)sheet?["properties"]?["sheetId"] ?? throw new FormatException("Copy the link from the specific worksheet tab.");
        }

        internal async Task<GoogleWorksheet> CreateRelease(string title, string worksheet, CancellationToken ct)
        {
            var body = new JObject { ["properties"] = new JObject { ["title"] = title },
                ["sheets"] = new JArray(new JObject { ["properties"] = new JObject { ["title"] = worksheet } }) };
            var result = await Post("", body, ct);
            return new GoogleWorksheet("https://docs.google.com/spreadsheets/d/" + (string)result["spreadsheetId"]
                + "/edit#gid=" + (int)result["sheets"][0]["properties"]["sheetId"]);
        }

        internal async Task<GoogleWorksheet> AddReleaseTab(GoogleWorksheet file, string title, CancellationToken ct)
        {
            var result = await Write(file, new JArray(new JObject { ["addSheet"] = new JObject {
                ["properties"] = new JObject { ["title"] = title } } }), ct);
            return new GoogleWorksheet("https://docs.google.com/spreadsheets/d/" + file.Document
                + "/edit#gid=" + (int)result["replies"][0]["addSheet"]["properties"]["sheetId"]);
        }

        private Task<JObject> Post(GoogleWorksheet target, string method, JObject body, CancellationToken ct) =>
            Post("/" + target.Document + ":" + method, body, ct);

        private async Task<JObject> Post(string path, JObject body, CancellationToken ct)
        {
            if (grant.NeedsRefresh) await Refresh(null, ct);
            string token = grant.AccessToken;
            if (string.IsNullOrEmpty(token)) throw SignInRequired();
            using var first = await Send(path, body, token, ct);
            if (first.StatusCode != HttpStatusCode.Unauthorized) return await ReadResult(first);

            // Only replay a request explicitly rejected by Google for authentication.
            await Refresh(token, ct);
            token = grant.AccessToken;
            if (string.IsNullOrEmpty(token)) throw SignInRequired();
            using var retry = await Send(path, body, token, ct);
            if (retry.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (token == grant.AccessToken) InvalidateGrant();
                throw SignInRequired();
            }
            return await ReadResult(retry);
        }

        private async Task<HttpResponseMessage> Send(string path, JObject body, string token, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://sheets.googleapis.com/v4/spreadsheets" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            return await http.SendAsync(request, ct);
        }

        private static async Task<JObject> ReadResult(HttpResponseMessage response)
        {
            string text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                string message = null;
                try { message = (string)Parse(text)["error"]?["message"]; } catch (JsonException) { }
                throw new IOException("Google Sheets (" + (int)response.StatusCode + "): " + (message ?? response.ReasonPhrase));
            }
            return Parse(text);
        }

        private static IOException SignInRequired() => new IOException("Google sign-in is required. Connect your Google account again.");

        private void InvalidateGrant()
        {
            grant.Clear();
            credentialsChanged?.Invoke();
        }

        private async Task Refresh(string rejectedToken, CancellationToken ct)
        {
            await refreshLock.WaitAsync(ct);
            try
            {
                if (!grant.SignedIn) throw SignInRequired();
                if (rejectedToken == null ? !grant.NeedsRefresh : rejectedToken != grant.AccessToken) return;
                if (!grant.CanRenew) { InvalidateGrant(); throw SignInRequired(); }
                var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token",
                    ["refresh_token"] = grant.RefreshToken, ["client_id"] = grant.ClientId };
                if (!string.IsNullOrEmpty(grant.ClientSecret)) form.Add("client_secret", grant.ClientSecret);
                using var content = new FormUrlEncodedContent(form);
                using var response = await http.PostAsync(TokenEndpoint, content, ct);
                string text = await response.Content.ReadAsStringAsync();
                ct.ThrowIfCancellationRequested();
                if (!grant.SignedIn) throw SignInRequired();
                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.BadRequest && (string)Parse(text)["error"] == "invalid_grant")
                    { InvalidateGrant(); throw SignInRequired(); }
                    throw new IOException("Google could not renew the session (" + (int)response.StatusCode + "). Try again.");
                }
                string previous = grant.RefreshToken;
                UpdateTokens(grant, Parse(text));
                if (previous != grant.RefreshToken) credentialsChanged?.Invoke();
            }
            finally { refreshLock.Release(); }
        }

        private static void UpdateTokens(GoogleSheetsGrant grant, JObject tokens)
        {
            string access = (string)tokens["access_token"];
            if (string.IsNullOrEmpty(access)) throw new IOException("Google returned no access token.");
            long lifetime = (long?)tokens["expires_in"] ?? 0;
            grant.ExpiresAt = lifetime > 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() + lifetime : 0;
            grant.AccessToken = access;
            if (!string.IsNullOrEmpty((string)tokens["refresh_token"])) grant.RefreshToken = (string)tokens["refresh_token"];
        }

        internal static JObject Parse(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            return JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }

        // Desktop OAuth client, ephemeral loopback port and PKCE. The access token stays in editor memory.
        internal static async Task<GoogleSheetsGrant> Connect(string clientFile, CancellationToken ct)
        {
            var installed = Parse(File.ReadAllText(clientFile))["installed"];
            string clientId = (string)installed?["client_id"];
            if (string.IsNullOrWhiteSpace(clientId)) throw new FormatException("Select the JSON file for a Google OAuth Desktop app client.");
            string nonce = RandomValue(), verifier = RandomValue();
            using var sha = SHA256.Create();
            string challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using var stop = timeout.Token.Register(listener.Stop);
                string redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
                string query = "client_id=" + Uri.EscapeDataString(clientId) + "&redirect_uri=" + Uri.EscapeDataString(redirect)
                    + "&scope=" + Uri.EscapeDataString("https://www.googleapis.com/auth/spreadsheets")
                    + "&response_type=code&access_type=offline&prompt=consent&state=" + nonce + "&code_challenge_method=S256&code_challenge=" + challenge;
                Application.OpenURL("https://accounts.google.com/o/oauth2/v2/auth?" + query);
                string code;
                while (true)
                {
                    using var socket = await listener.AcceptTcpClientAsync();
                    using var close = timeout.Token.Register(socket.Close);
                    var stream = socket.GetStream();
                    using var input = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    string line = await input.ReadLineAsync();
                    string[] parts = line?.Split(' ');
                    if (parts == null || parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/?", StringComparison.Ordinal)) continue;
                    var values = new Uri(redirect + parts[1].Substring(1)).Query.TrimStart('?').Split('&')
                        .Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2)
                        .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                    if (!values.TryGetValue("state", out var state) || state != nonce) continue;
                    var reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: text/plain\r\n\r\nReturn to the Unity Editor.");
                    await stream.WriteAsync(reply, 0, reply.Length, timeout.Token);
                    if (!values.TryGetValue("code", out code)) throw new InvalidOperationException("Google sign-in was cancelled or declined.");
                    break;
                }
                var form = new Dictionary<string, string> { ["client_id"] = clientId, ["code"] = code,
                    ["code_verifier"] = verifier, ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code" };
                if (installed["client_secret"] != null) form.Add("client_secret", (string)installed["client_secret"]);
                using var content = new FormUrlEncodedContent(form);
                using var response = await Client.PostAsync(TokenEndpoint, content, timeout.Token);
                response.EnsureSuccessStatusCode();
                var tokens = Parse(await response.Content.ReadAsStringAsync());
                timeout.Token.ThrowIfCancellationRequested();
                var grant = new GoogleSheetsGrant { ClientId = clientId, ClientSecret = (string)installed["client_secret"] };
                UpdateTokens(grant, tokens);
                return grant;
            }
            catch (Exception) when (timeout.IsCancellationRequested)
            { throw new OperationCanceledException("Google sign-in expired or was cancelled."); }
            finally { listener.Stop(); }
        }

        private static string RandomValue()
        {
            using var rng = RandomNumberGenerator.Create(); var bytes = new byte[32]; rng.GetBytes(bytes);
            return Base64Url(bytes);
        }
        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
