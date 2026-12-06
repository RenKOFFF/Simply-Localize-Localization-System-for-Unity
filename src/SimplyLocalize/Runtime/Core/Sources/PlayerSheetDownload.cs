using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace SimplyLocalize
{
    internal static class PlayerSheetDownload
    {
        internal const int MaxBytes = 2 * 1024 * 1024;
        internal static readonly UTF8Encoding Utf8 = new(false, true);
#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void JS_FileSystem_Sync();
#endif
        internal static async Task<string> Fetch(string url, Stopwatch elapsed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var request = new UnityWebRequest(url, "GET");
            var body = new BoundedDownload();
            request.downloadHandler = body;
            request.timeout = 3;
            request.redirectLimit = 5;
            var op = request.SendWebRequest();
            while (!op.isDone)
            {
                if (token.IsCancellationRequested || elapsed.ElapsedMilliseconds >= 3000)
                {
                    request.Abort();
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("Timed out reading the published worksheet.");
                }
                await Task.Yield();
            }
            token.ThrowIfCancellationRequested();
            if (request.responseCode == 401 || request.responseCode == 403)
                throw new IOException($"Google requires sign-in ({request.responseCode}). Use a viewer link readable without signing in, or publish this worksheet as CSV.");
            if (request.result != UnityWebRequest.Result.Success)
                throw new IOException("Worksheet download failed (" + request.responseCode + "): " + request.error);
            return body.Read();
        }

        private sealed class BoundedDownload : DownloadHandlerScript
        {
            private readonly MemoryStream bytes = new();
            internal BoundedDownload() : base(new byte[32 * 1024]) { }
            protected override bool ReceiveData(byte[] data, int length)
            {
                if (data == null || bytes.Length + length > MaxBytes) return false;
                bytes.Write(data, 0, length);
                return true;
            }
            internal string Read() => Utf8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
        }

        internal static string Hash(string text)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(text))).Replace("-", "");
        }

        internal static string ReadCache(string path, string schema = "")
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxBytes + 65) return null;
            string record = File.ReadAllText(path, Utf8);
            if (record.Length < 65 || record[64] != '\n') return null;
            string csv = record.Substring(65);
            return record.StartsWith(Hash(schema + "\n" + csv) + "\n", StringComparison.Ordinal) ? csv : null;
        }

        internal static void SaveCache(string path, string csv, string schema = "")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, Hash(schema + "\n" + csv) + "\n" + csv, Utf8);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
#if UNITY_WEBGL && !UNITY_EDITOR
                JS_FileSystem_Sync();
#endif
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
