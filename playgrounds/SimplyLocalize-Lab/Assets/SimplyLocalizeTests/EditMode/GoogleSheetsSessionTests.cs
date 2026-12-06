using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SimplyLocalize.Editor.Data;

namespace SimplyLocalize.Tests
{
    internal sealed class GoogleSheetsSessionTests
    {
        private readonly GoogleWorksheet target = new("https://docs.google.com/spreadsheets/d/test/edit#gid=17");
        private GoogleSheetsGrant grant;
        private TokenServer server;
        private HttpClient http;
        private GoogleSheetsApi api;

        [SetUp] public void SetUp()
        {
            grant = new GoogleSheetsGrant { AccessToken = "first", RefreshToken = "renew", ClientId = "desktop", ExpiresAt = 1 };
            server = new TokenServer(); http = new HttpClient(server); api = new GoogleSheetsApi(grant, http);
        }
        [TearDown] public void TearDown() => http.Dispose();
        private void Read() => api.Read(target, default).GetAwaiter().GetResult();

        [Test] public void RenewsExpiredAccessAndReusesItForTheNextRequest()
        {
            Read(); Read();
            Assert.That(server.Refreshes, Is.EqualTo(1));
            Assert.That(server.Calls, Is.EqualTo(2));
            Assert.That(grant.RefreshToken, Is.EqualTo("rotated"));
            Assert.That(grant.NeedsRefresh, Is.False);
        }

        [Test] public void AuthenticationRejectionRefreshesAndRetriesOnce()
        {
            grant.ExpiresAt = long.MaxValue;
            Read();
            Assert.That(server.Refreshes, Is.EqualTo(1)); Assert.That(server.Calls, Is.EqualTo(2));
        }

        [Test] public void TemporaryRefreshFailurePreservesSessionAndRevocationClearsIt()
        {
            server.RefreshStatus = HttpStatusCode.ServiceUnavailable;
            Assert.Throws<IOException>(Read); Assert.That(grant.SignedIn, Is.True);
            Assert.That(server.Calls, Is.Zero);
            server.RefreshStatus = HttpStatusCode.BadRequest;
            Assert.Throws<IOException>(Read); Assert.That(grant.SignedIn, Is.False);
            Assert.That(grant.RefreshToken, Is.Null); Assert.That(grant.ClientId, Is.Null);
        }

        [Test] public void WriteWithUncertainOutcomeIsNeverReplayed()
        {
            grant.AccessToken = "second"; grant.ExpiresAt = long.MaxValue;
            server.SheetStatus = HttpStatusCode.ServiceUnavailable;
            Assert.Throws<IOException>(() => api.Write(target, new JArray(), default).GetAwaiter().GetResult());
            Assert.That(server.Calls, Is.EqualTo(1)); Assert.That(server.Refreshes, Is.Zero);
            Assert.That(grant.SignedIn, Is.True);
        }

#if UNITY_EDITOR_WIN
        [Test] public void SavedAccessIsProjectScopedAndRefreshesWithoutAnAccessToken()
        {
            string path = Path.Combine(Path.GetTempPath(), "SimplyLocalize-Sheets-Vault-" + Guid.NewGuid().ToString("N"));
            var store = new GoogleSheetsCredentialStore(path);
            try
            {
                grant.ClientSecret = "fixture-secret";
                store.Save(grant);
                Assert.That(new GoogleSheetsCredentialStore(path + "-other").Load(), Is.Null);
                var restored = new GoogleSheetsCredentialStore(path).Load();
                Assert.That(restored.AccessToken, Is.Null.Or.Empty);
                Assert.That(restored.ClientSecret, Is.EqualTo("fixture-secret"));
                Assert.That(restored.NeedsRefresh, Is.True);
                api = new GoogleSheetsApi(restored, http, () =>
                {
                    if (restored.CanRenew) store.Save(restored);
                    else store.Delete();
                });
                Read();
                Assert.That(server.Refreshes, Is.EqualTo(1));
                Assert.That(store.Load().RefreshToken, Is.EqualTo("rotated"));
                restored.ExpiresAt = 1;
                server.ExpectedRefresh = "rotated";
                server.RefreshStatus = HttpStatusCode.BadRequest;
                Assert.Throws<IOException>(Read);
                Assert.That(store.Load(), Is.Null);
            }
            finally { store.Delete(); }
        }
#endif

        private sealed class TokenServer : HttpMessageHandler
        {
            internal HttpStatusCode RefreshStatus = HttpStatusCode.OK, SheetStatus = HttpStatusCode.OK;
            internal string ExpectedRefresh = "renew";
            internal int Calls, Refreshes;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            {
                if (req.RequestUri.Host == "oauth2.googleapis.com")
                {
                    Refreshes++;
                    Assert.That(await req.Content.ReadAsStringAsync(), Does.Contain("grant_type=refresh_token").And.Contain("client_id=desktop").And.Contain("refresh_token=" + ExpectedRefresh));
                    return new HttpResponseMessage(RefreshStatus) { Content = new StringContent(RefreshStatus == HttpStatusCode.OK
                        ? "{\"access_token\":\"second\",\"refresh_token\":\"rotated\",\"expires_in\":3600}" : "{\"error\":\"invalid_grant\"}") };
                }
                Assert.That(req.RequestUri.Host, Is.EqualTo("sheets.googleapis.com"));
                Calls++;
                return new HttpResponseMessage(req.Headers.Authorization.Parameter == "second" ? SheetStatus : HttpStatusCode.Unauthorized)
                    { Content = new StringContent("{}") };
            }
        }
    }
}
