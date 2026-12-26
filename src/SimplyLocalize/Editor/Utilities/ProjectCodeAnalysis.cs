using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Compilation;

namespace SimplyLocalize.Editor.Utilities
{
    internal sealed class ProjectCodeAnalysis
    {
        // Capture Unity state on the main thread. The compiler can then run in a worker.
        private readonly string data = EditorApplication.applicationContentsPath;
        private readonly string unity = UnityEngine.Application.unityVersion;
        private readonly string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ProjectCodeAnalysis).Assembly)?.resolvedPath;

        internal sealed class Group
        {
            public string[] files, references, defines;
        }

        internal static Group[] Groups(AssembliesType type) =>
            CompilationPipeline.GetAssemblies(type)
                .Select(a => new Group
                {
                    files = a.sourceFiles.Select(p => p.Replace('\\', '/')).Select(p => Path.IsPathRooted(p) ? FileUtil.GetProjectRelativePath(p) : p)
                        .Where(p => p != null && p.StartsWith("Assets/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray(),
                    references = a.allReferences, defines = a.defines
                }).Where(a => a.files.Length != 0).ToArray();

        // Keep Roslyn out of the editor AppDomain, player and UPM dependency graph.
        internal T[] Analyze<T>(string input, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            string roslyn = Path.Combine(data, "DotNetSdkRoslyn");
            string runtime = Path.Combine(data, "NetCoreRuntime");
            string dotnet = Path.Combine(runtime, Path.DirectorySeparatorChar == '\\' ? "dotnet.exe" : "dotnet");
            string sdk = Directory.GetDirectories(Path.Combine(runtime, "shared", "Microsoft.NETCore.App")).OrderByDescending(x => x).First();
            if (package == null) throw new InvalidOperationException("Cannot locate the analysis tool in this installation.");
            string tools = Path.Combine(package, "Editor/Utilities");
            string root = Path.GetFullPath("Library/SimplyLocalize/Review");
            string work = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                var libraries = new[] { "Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll" };
                var sources = new[] { "SetCallAnalysis", "ResourcePathAnalysis" }
                    .Select(name => File.ReadAllText(Path.Combine(tools, name + ".cs.txt"))).ToArray();
                var versions = libraries.Append("csc.dll").Select(name => FileVersionInfo.GetVersionInfo(Path.Combine(roslyn, name)).FileVersion);
                using var sha = SHA256.Create();
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\0", new[] { unity, sdk }.Concat(versions).Concat(sources))));
                string cache = Path.Combine(root, "tool-" + BitConverter.ToString(hash, 0, 16).Replace("-", ""));
                if (!File.Exists(Path.Combine(cache, "review.dll")))
                {
                    // Compile privately. Only a complete tool becomes visible to concurrent reviews.
                    string build = Directory.CreateDirectory(Path.Combine(work, "tool")).FullName;
                    foreach (string name in libraries) File.Copy(Path.Combine(roslyn, name), Path.Combine(build, name));
                    File.Copy(Path.Combine(roslyn, "csc.runtimeconfig.json"), build + "/review.runtimeconfig.json");
                    var references = Directory.GetFiles(sdk, "*.dll").Where(p => (Path.GetFileName(p).StartsWith("System.") && !p.EndsWith(".Native.dll")) || Path.GetFileName(p) == "netstandard.dll")
                        .Concat(Directory.GetFiles(build, "*.dll"));
                    for (int i = 0; i < sources.Length; i++) File.WriteAllText(work + "/" + i + ".cs", sources[i]);
                    File.WriteAllLines(work + "/compile.rsp", references.Select(p => "-r:\"" + p + "\"")
                        .Append("-out:\"" + build + "/review.dll\"")
                        .Concat(Directory.GetFiles(work, "*.cs").Select(p => "\"" + p + "\"")));
                    Run(dotnet, "\"" + roslyn + "/csc.dll\" -nologo -noconfig -nostdlib @\"" + work + "/compile.rsp\"", token);
                    try { Directory.Move(build, cache); }
                    catch (IOException) when (File.Exists(Path.Combine(cache, "review.dll"))) { }
                }
                token.ThrowIfCancellationRequested();
                File.WriteAllText(work + "/request.json", input);
                Run(dotnet, "\"" + cache + "/review.dll\" \"" + work + "/request.json\" \"" + work + "/result.json\"", token);
                return JsonConvert.DeserializeObject<T[]>(File.ReadAllText(work + "/result.json"));
            }
            finally { Directory.Delete(work, true); }
        }

        private static void Run(string program, string args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(new ProcessStartInfo(program, args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            void Stop()
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            using var registration = token.Register(Stop);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000)) { Stop(); process.WaitForExit(5000); throw new TimeoutException("Compiler analysis timed out."); }
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException(output.Result + errors.Result);
        }
    }
}
