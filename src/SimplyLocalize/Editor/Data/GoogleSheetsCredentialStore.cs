#if UNITY_EDITOR_WIN
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SimplyLocalize.Editor.Data
{
    internal sealed class GoogleSheetsCredentialStore
    {
        private const uint Generic = 1, PersistForUserOnThisComputer = 2;
        private const int NotFound = 1168, MaxBlobBytes = 2560;
        private readonly string target;

        internal GoogleSheetsCredentialStore(string projectPath)
        {
            string path = Path.GetFullPath(projectPath).TrimEnd('\\', '/').ToUpperInvariant();
            target = "SimplyLocalize/GoogleSheets/" + GoogleWorksheet.Hash(path);
        }

        internal GoogleSheetsGrant Load()
        {
            if (!CredReadW(target, Generic, 0, out var ptr))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == NotFound) return null;
                throw StorageError("read", error);
            }
            try
            {
                var record = Marshal.PtrToStructure<Credential>(ptr);
                if (record.Size == 0 || record.Size > MaxBlobBytes)
                    throw new IOException("Invalid saved Google sign-in. Connect your Google account again.");
                var bytes = new byte[record.Size];
                try
                {
                    Marshal.Copy(record.Blob, bytes, 0, bytes.Length);
                    var data = GoogleSheetsApi.Parse(Encoding.UTF8.GetString(bytes));
                    var grant = new GoogleSheetsGrant { RefreshToken = (string)data["refresh_token"],
                        ClientId = (string)data["client_id"], ClientSecret = (string)data["client_secret"] };
                    if (!grant.CanRenew) throw new FormatException();
                    return grant;
                }
                catch (Exception e) when (e is JsonException || e is FormatException || e is ArgumentException || e is InvalidCastException)
                {
                    // Parse errors may include fragments of the credential.
                    throw new IOException("Invalid saved Google sign-in. Connect your Google account again.");
                }
                finally { Array.Clear(bytes, 0, bytes.Length); }
            }
            finally { CredFree(ptr); }
        }

        internal void Save(GoogleSheetsGrant grant)
        {
            var data = new JObject { ["refresh_token"] = grant.RefreshToken,
                ["client_id"] = grant.ClientId, ["client_secret"] = grant.ClientSecret };
            var bytes = Encoding.UTF8.GetBytes(data.ToString(Formatting.None));
            try
            {
                if (bytes.Length > MaxBlobBytes) throw new IOException("The Google credential exceeds the Windows Credential Manager size limit.");
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    var record = new Credential { Type = Generic, Target = target, User = "Google Sheets",
                        Size = (uint)bytes.Length, Blob = pin.AddrOfPinnedObject(), Persist = PersistForUserOnThisComputer };
                    if (!CredWriteW(ref record, 0)) throw StorageError("save", Marshal.GetLastWin32Error());
                }
                finally { pin.Free(); }
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        internal void Delete()
        {
            if (CredDeleteW(target, Generic, 0)) return;
            int error = Marshal.GetLastWin32Error();
            if (error != NotFound) throw StorageError("remove", error);
        }

        private static IOException StorageError(string action, int error) =>
            new IOException("Windows Credential Manager could not " + action + " the Google sign-in (Windows error " + error + ").");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            internal uint Flags, Type;
            internal string Target, Comment;
            internal System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            internal uint Size;
            internal IntPtr Blob;
            internal uint Persist, AttributeCount;
            internal IntPtr Attributes, Alias;
            internal string User;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CredWriteW(ref Credential credential, uint flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CredDeleteW(string target, uint type, uint flags);
        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern void CredFree(IntPtr buffer);
    }
}
#endif
