using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Mono.Cecil;

namespace Preon
{
    internal static class Program
    {
        private static readonly string[] BuildOpts = { "add", "out", "icon" };

        private static int Main(string[] args)
        {
            var opts = GetOpts(args);

            try
            {
                // Repack mode: generate a new exe with added resources/icon.
                if (opts.Keys.Intersect(BuildOpts).Any())
                    return RunBuildMode(opts);

                // 1. Extract native payloads (libwebui, libffi, webui.min.h) to a
                //    temp dir. Costura handles managed assemblies; these are the
                //    embedded native binaries.
                string nativeDir = EmbeddedResourceExtractor.ExtractNativePayloads();

                // Headless FFI smoke test: verifies libffi load, header parse,
                // native library load, and closure creation, then exits.
                if (opts.ContainsKey("selftest"))
                {
                    using (var host = new WebUiHost(nativeDir))
                        host.SelfTest();
                    return 0;
                }

                // 2. Decide what to show. The default is served from embedded
                //    resources by the file handler (no disk extraction);
                //    -folder / -file pass through to disk.
                string content;
                if (opts.TryGetValue("folder", out var folders) && folders.Count > 0)
                    content = folders[0];
                else if (opts.TryGetValue("file", out var files) && files.Count > 0)
                    content = files[0];
                else
                    content = "index.html";

                int width = 0, height = 0;
                if (opts.TryGetValue("size", out var sizes) && sizes.Count > 0)
                    ParseSize(sizes[0], out width, out height);

                // 3. Runtime titlebar icon: -iconfile overrides the embedded app_icon.svg.
                string iconSvg = null, iconFile = null;
                if (opts.TryGetValue("iconfile", out var iconFiles) && iconFiles.Count > 0)
                {
                    string p = iconFiles[0];
                    if (p.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                        iconSvg = File.ReadAllText(p);
                    else
                        iconFile = p;
                }
                else
                {
                    iconSvg = ReadEmbeddedText("app_icon.svg");
                }

                int closeTimeout = 1000;
                if (opts.TryGetValue("closetimeout", out var timeouts) && timeouts.Count > 0)
                    int.TryParse(timeouts[0], out closeTimeout);

                // 4. Wire the host and the reflection bridge, then run the UI loop.
                var remote = new BridgeRemoteObject();
                using (var host = new WebUiHost(nativeDir))
                {
                    host.CloseTimeout = closeTimeout;
                    host.IconSvg = iconSvg;
                    host.IconFile = iconFile;
                    var bridge = new Bridge(host, remote);
                    host.SyncDispatcher = bridge.Dispatch;
                    host.Show(content, bridge.Handle, width, height);
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("preon: " + ex.Message);
                if (opts.ContainsKey("debug"))
                    Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }

        // ------------------------------------------------------------------ repack mode

        private static int RunBuildMode(Dictionary<string, List<string>> opts)
        {
            if (!opts.ContainsKey("out") || opts["out"].Count == 0)
            {
                Console.Error.WriteLine("preon: -out <name> is required in build mode.");
                return 1;
            }

            string outBase = opts["out"][0];
            string iconFile = opts.ContainsKey("icon") && File.Exists(opts["icon"][0]) ? opts["icon"][0] : null;
            var addFiles = opts.ContainsKey("add") ? opts["add"].Where(File.Exists).ToList() : new List<string>();

            bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            string asmLocation = Assembly.GetExecutingAssembly().Location;
            string baseDir = Path.GetDirectoryName(asmLocation);

#if NETFRAMEWORK
            // net48: single self-contained exe (the assembly IS the exe).
            string outExe = outBase + ".exe";
            string tempExe = Path.Combine(Path.GetTempPath(), $"preon_build_{Guid.NewGuid():N}.exe");
            AddEmbeddedResources(asmLocation, tempExe, addFiles);
            try
            {
                if (iconFile != null)
                {
                    AssemblyIconInjector.InjectIconIntoPe(tempExe, iconFile, outExe);
                    if (opts.ContainsKey("debug"))
                        Console.WriteLine(AssemblyIconInjector.Validate(outExe));
                }
                else
                {
                    File.Copy(tempExe, outExe, overwrite: true);
                }
            }
            finally
            {
                try { File.Delete(tempExe); } catch { }
            }
            Console.WriteLine($"wrote {outExe}");
#else
            // net8.0: apphost + dll + runtimeconfig + deps, renamed to the -out base.
            string outDll = outBase + ".dll";
            string outApphost = windows ? outBase + ".exe" : outBase;
            string apphost = Path.Combine(baseDir, windows ? "preon.exe" : "preon");
            string runtimeconfig = Path.Combine(baseDir, "preon.runtimeconfig.json");
            string deps = Path.Combine(baseDir, "preon.deps.json");

            string tempDll = Path.Combine(Path.GetTempPath(), $"preon_build_{Guid.NewGuid():N}.dll");
            AddEmbeddedResources(asmLocation, tempDll, addFiles);
            try
            {
                File.Copy(tempDll, outDll, overwrite: true);
            }
            finally
            {
                try { File.Delete(tempDll); } catch { }
            }

            if (iconFile != null)
                AssemblyIconInjector.InjectIconIntoPe(apphost, iconFile, outApphost);
            else
                File.Copy(apphost, outApphost, overwrite: true);

            // The .NET apphost embeds its managed DLL name ("preon.dll") rather than
            // deriving it from its own filename, so patch it to `<out>.dll` for the
            // renamed apphost to load the repacked dll.
            PatchAppHostDllName(outApphost, outDll);

            if (File.Exists(runtimeconfig))
                File.Copy(runtimeconfig, outBase + ".runtimeconfig.json", overwrite: true);
            if (File.Exists(deps))
                File.Copy(deps, outBase + ".deps.json", overwrite: true);

            Console.WriteLine($"wrote {outApphost} + {outDll}");
#endif
            return 0;
        }

        /// <summary>
        /// Rewrites the apphost's embedded managed-assembly name ("preon.dll") to the
        /// given DLL name. The .NET apphost stores this name in a null-padded region
        /// near the end of the binary, so a longer/shorter name is written in place
        /// (bounded to keep within the padding).
        /// </summary>
        private static void PatchAppHostDllName(string apphostPath, string outDllName)
        {
            const int MaxName = 255;

            byte[] data = File.ReadAllBytes(apphostPath);
            byte[] needle = System.Text.Encoding.ASCII.GetBytes("preon.dll");
            int idx = IndexOfBytes(data, needle);
            if (idx < 0)
                throw new InvalidOperationException("apphost does not contain the embedded DLL name 'preon.dll'");

            byte[] name = System.Text.Encoding.ASCII.GetBytes(outDllName);
            if (name.Length >= MaxName)
                throw new InvalidOperationException($"Output DLL name '{outDllName}' is too long (max {MaxName - 1} chars).");

            // The embedded name is followed by null padding; clear a bounded region
            // and write the new null-terminated name.
            Array.Clear(data, idx, MaxName + 1);
            Buffer.BlockCopy(name, 0, data, idx, name.Length);
            File.WriteAllBytes(apphostPath, data);
        }

        private static int IndexOfBytes(byte[] data, byte[] needle)
        {
            for (int i = 0; i <= data.Length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (data[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static void AddEmbeddedResources(string inputAssembly, string outputAssembly, IEnumerable<string> addFiles)
        {
            var assdef = AssemblyDefinition.ReadAssembly(inputAssembly);
            try
            {
                var resources = assdef.MainModule.Resources;
                foreach (string file in addFiles)
                {
                    string logicalName = Path.GetFileName(file);
                    var existing = resources.OfType<EmbeddedResource>()
                        .Where(r => r.Name == logicalName).ToList();
                    foreach (var e in existing)
                        resources.Remove(e);
                    resources.Add(new EmbeddedResource(logicalName, Mono.Cecil.ManifestResourceAttributes.Public, File.OpenRead(file)));
                }
                assdef.Write(outputAssembly);
            }
            finally
            {
                assdef.Dispose();
            }
        }

        // ------------------------------------------------------------------ helpers

        private static string ReadEmbeddedText(string name)
        {
            var asm = Assembly.GetExecutingAssembly();
            if (Array.IndexOf(asm.GetManifestResourceNames(), name) < 0)
                return null;
            using (Stream s = asm.GetManifestResourceStream(name))
            using (var r = new StreamReader(s))
                return r.ReadToEnd();
        }

        private static void ParseSize(string s, out int width, out int height)
        {
            width = 0; height = 0;
            var parts = s.Split(new[] { 'x', 'X', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            {
                width = w; height = h;
            }
        }

        /// <summary>Minimal wion-style option parser: -key value... / --key value...</summary>
        private static Dictionary<string, List<string>> GetOpts(string[] args)
        {
            var res = new Dictionary<string, List<string>>();
            string ckey = "";
            res[ckey] = new List<string>();
            foreach (string arg in args)
            {
                int offset = 0;
                if (arg.Length > 0 && arg[0] == '-')
                {
                    offset = 1;
                    if (arg.Length > 1 && arg[1] == '-') offset = 2;
                }

                if (offset > 0)
                {
                    ckey = arg.Substring(offset);
                    if (!res.ContainsKey(ckey))
                        res[ckey] = new List<string>();
                }
                else
                {
                    res[ckey].Add(arg);
                }
            }
            return res;
        }
    }
}
