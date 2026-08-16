using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using MessagePack;

namespace Preon
{
    /// <summary>
    /// Serves embedded manifest resources (the bundled <c>index.html</c>,
    /// <c>preon.js</c>, and any resources added at repack time with <c>-add</c>)
    /// straight from memory through WebUI's custom file handler — nothing is
    /// extracted to disk.
    ///
    /// It also implements a <em>synchronous</em> bridge: a GET to
    /// <c>/__preon_sync__/&lt;base64url&gt;</c> is dispatched on the server thread and
    /// the result returned as the HTTP body, so JS can make a blocking
    /// <c>XMLHttpRequest</c> (e.g. from a constructor, where <c>await</c> is
    /// unavailable).
    ///
    /// WebUI's handler contract: return a <c>webui_malloc</c>'d buffer containing a
    /// full HTTP response (status line + headers + body) and write the total byte
    /// count into the <c>int* length</c> output parameter. Return <c>IntPtr.Zero</c>
    /// for a resource this server doesn't own so WebUI falls back to disk (which is
    /// how <c>-folder</c>/<c>-file</c> keep working).
    /// </summary>
    public sealed class EmbeddedFileServer
    {
        private const string SyncPrefix = "/__preon_sync__/";

        private readonly WebUiHost _host;
        private readonly Assembly _assembly;
        private readonly string[] _names;

        public EmbeddedFileServer(WebUiHost host)
        {
            _host = host;
            _assembly = Assembly.GetExecutingAssembly();
            _names = _assembly.GetManifestResourceNames();
        }

        /// <summary>
        /// Set by the host before <see cref="Handle"/> is registered, to dispatch the
        /// synchronous HTTP bridge calls. Signature: (method, args) → base64 msgpack.
        /// </summary>
        public Func<string, object[], string> SyncDispatcher { get; set; }

        /// <summary>The WebUI file handler callback (bound as a libffi closure).</summary>
        public IntPtr Handle(string filename, IntPtr lengthPtr)
        {
            try
            {
                if (filename != null && SyncDispatcher != null &&
                    filename.StartsWith(SyncPrefix, StringComparison.Ordinal))
                {
                    return HandleSync(filename.Substring(SyncPrefix.Length), lengthPtr);
                }

                byte[] data = Resolve(filename);
                if (data == null)
                    return IntPtr.Zero; // not ours → let WebUI serve from disk

                string mime = _host.GetMimeType(filename);
                if (string.IsNullOrEmpty(mime))
                    mime = "application/octet-stream";

                byte[] header = Encoding.UTF8.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: " + mime + "\r\n" +
                    "Content-Length: " + data.Length + "\r\n" +
                    "Cache-Control: no-cache\r\n\r\n");

                int total = header.Length + data.Length;
                IntPtr ptr = _host.Malloc(total);
                if (ptr == IntPtr.Zero)
                    return IntPtr.Zero;

                Marshal.Copy(header, 0, ptr, header.Length);
                Marshal.Copy(data, 0, ptr + header.Length, data.Length);
                Marshal.WriteInt32(lengthPtr, total);
                return ptr;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private IntPtr HandleSync(string base64Url, IntPtr lengthPtr)
        {
            byte[] requestBytes = FromBase64Url(base64Url);
            BridgeRequest req = MessagePackSerializer.Deserialize<BridgeRequest>(
                requestBytes, MessagePack.Resolvers.ContractlessStandardResolver.Options);

            // The dispatcher already returns base64 msgpack (a text string).
            string resultB64 = SyncDispatcher(req.m, req.args);

            byte[] body = Encoding.UTF8.GetBytes(resultB64);
            byte[] header = Encoding.UTF8.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Cache-Control: no-cache\r\n\r\n");

            int total = header.Length + body.Length;
            IntPtr ptr = _host.Malloc(total);
            if (ptr == IntPtr.Zero)
                return IntPtr.Zero;

            Marshal.Copy(header, 0, ptr, header.Length);
            Marshal.Copy(body, 0, ptr + header.Length, body.Length);
            Marshal.WriteInt32(lengthPtr, total);
            return ptr;
        }

        private static byte[] FromBase64Url(string s)
        {
            string b64 = s.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }
            return Convert.FromBase64String(b64);
        }

        private byte[] Resolve(string filename)
        {
            string name = (filename ?? "").TrimStart('/');
            if (string.IsNullOrEmpty(name))
                return null;

            // Try the path as-is (allowing resources to keep a directory prefix),
            // then the bare file name (mirroring wion's flat logical names).
            string[] candidates = name.Contains("/")
                ? new[] { name, Path.GetFileName(name) }
                : new[] { name };

            foreach (string candidate in candidates)
            {
                foreach (string n in _names)
                {
                    if (string.Equals(n, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        using (Stream s = _assembly.GetManifestResourceStream(n))
                        using (MemoryStream ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            return ms.ToArray();
                        }
                    }
                }
            }
            return null;
        }
    }
}
