using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Preon
{
    /// <summary>
    /// Extracts native binaries (and the restricted WebUI header) that are embedded
    /// as manifest resources into a per-process temp directory. Costura.Fody handles
    /// managed assemblies; this handles the native <c>*.so</c>/<c>*.dll</c> payloads
    /// and the FfiSharp header, which must exist as real files on disk at runtime.
    /// </summary>
    public static class EmbeddedResourceExtractor
    {
        /// <summary>
        /// Extracts the platform-appropriate payloads and returns the temp directory
        /// that now contains <c>libwebui-2.*</c>, <c>libffi*</c>, and
        /// <c>webui.min.h</c>.
        /// </summary>
        public static string ExtractNativePayloads()
        {
            string dir = Path.Combine(Path.GetTempPath(), "preon", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);

            Assembly asm = Assembly.GetExecutingAssembly();

            // (logical name, output file name) for the current platform.
            var wanted = new List<(string logical, string file)>();

            bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            bool x86 = RuntimeInformation.ProcessArchitecture == Architecture.X86;

            if (windows)
            {
                wanted.Add(("native.win-x64.libwebui-2.dll", "libwebui-2.dll"));
                wanted.Add(x86
                    ? ("native.win-x86.libffi-8.dll", "libffi-8.dll")
                    : ("native.win-x64.libffi-8.dll", "libffi-8.dll"));
            }
            else
            {
                wanted.Add(("native.linux.libwebui-2.so", "libwebui-2.so"));
                wanted.Add(("native.linux.libffi.so.8", "libffi.so.8"));
            }

            wanted.Add(("webui.min.h", "webui.min.h"));

            var names = new HashSet<string>(asm.GetManifestResourceNames(), StringComparer.Ordinal);
            foreach (var (logical, file) in wanted)
            {
                if (!names.Contains(logical))
                    throw new FileNotFoundException(
                        $"Embedded resource '{logical}' is missing from the executable. " +
                        "Rebuild preon with the native libraries present.");

                string path = Path.Combine(dir, file);
                using (Stream s = asm.GetManifestResourceStream(logical))
                using (FileStream fs = File.Create(path))
                    s.CopyTo(fs);
            }

            // On Windows, make the temp dir discoverable by WebUI's LoadLibrary for
            // WebView2Loader.dll (and as a general search path).
            if (windows)
            {
                try { SetDllDirectory(dir); } catch { }
                Environment.SetEnvironmentVariable(
                    "PATH", dir + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
            }

            return dir;
        }

        /// <summary>Extracts an embedded string resource to a temp file and returns its path.</summary>
        public static string ExtractTextResource(string logicalName, string outputFileName, string directory)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(logicalName))
            using (StreamReader r = new StreamReader(s))
            {
                string text = r.ReadToEnd();
                string path = Path.Combine(directory, outputFileName);
                File.WriteAllText(path, text);
                return path;
            }
        }

        /// <summary>Extracts an embedded binary resource to a temp file and returns its path.</summary>
        public static string ExtractBinaryResource(string logicalName, string outputFileName, string directory)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string path = Path.Combine(directory, outputFileName);
            using (Stream s = asm.GetManifestResourceStream(logicalName))
            using (FileStream fs = File.Create(path))
                s.CopyTo(fs);
            return path;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);
    }
}
