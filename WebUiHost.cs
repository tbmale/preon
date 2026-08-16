using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FfiSharp;
using MessagePack;

namespace Preon
{
    /// <summary>Signature of WebUI's <c>webui_set_file_handler</c> callback.</summary>
    internal delegate IntPtr FileHandlerCallback(string filename, IntPtr lengthPtr);

    /// <summary>Signature of WebUI's <c>webui_set_close_handler_wv</c> callback (bool → byte).</summary>
    internal delegate byte CloseHandlerCallback(ulong window);

    /// <summary>
    /// Loads the WebUI native library through FfiSharp (libffi) and owns it for the
    /// process lifetime. Provides a thin wrapper over the <c>webui_*</c> C functions
    /// declared in <c>webui.min.h</c>. Callback closures created for
    /// <c>webui_bind</c>/<c>webui_set_file_handler</c>/<c>webui_set_close_handler_wv</c>
    /// are retained by FfiSharp's callback registry for as long as this host (and
    /// therefore its <see cref="FfiLibrary"/>) is alive.
    /// </summary>
    public sealed class WebUiHost : IDisposable
    {
        private readonly FfiLibrary _lib;
        private readonly EmbeddedFileServer _server;
        private readonly int _eventTypeOffset;

        private long _window;
        private bool _disposed;

        // Close/signaling state.
        private readonly object _closeSync = new object();
        private Timer _closeTimer;
        private bool _closing;
        private bool _aborted;

        // Window size is tracked here because WebUI has no dimension getter.
        private int _width;
        private int _height;

        public WebUiHost(string nativeDir)
        {
            bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

            string libWebui = Path.Combine(nativeDir, windows ? "libwebui-2.dll" : "libwebui-2.so");
            string libFfi = Path.Combine(nativeDir, windows ? "libffi-8.dll" : "libffi.so.8");
            string header = Path.Combine(nativeDir, "webui.min.h");

            var options = new FfiLoadOptions
            {
                // Costura embeds FfiSharp.dll, which defeats its default "libffi next
                // to the assembly" scan of AppContext.BaseDirectory. Point it at the
                // extracted libffi explicitly.
                LibFfiPath = libFfi,
            };

            _lib = Ffi.LoadLibrary(libWebui, header, options);

            // event_type is the second size_t field in webui_event_t; read its offset
            // from FfiSharp's computed layout so we don't hard-code the ABI.
            _eventTypeOffset = _lib.GetStructType("webui_event_t").GetField("event_type").Offset;

            _server = new EmbeddedFileServer(this);
        }

        /// <summary>The WebUI window number (available after <see cref="Show"/>).</summary>
        public long Window => _window;

        /// <summary>Time to wait for the JS <c>abortclose</c> before force-closing.</summary>
        public int CloseTimeout { get; set; } = 1000;

        /// <summary>Raised when the window requests to close (before the timeout elapses).</summary>
        public event EventHandler CloseRequested;

        /// <summary>The SVG (or PNG) icon applied before the window is shown.</summary>
        public string IconSvg { get; set; }

        /// <summary>The path to an icon file applied before the window is shown.</summary>
        public string IconFile { get; set; }

        // ------------------------------------------------------------------ bridge plumbing

        public string GetString(IntPtr e)
        {
            return (string)_lib.GetFunction("webui_get_string").Invoke(e);
        }

        public long GetInt(IntPtr e)
        {
            return Convert.ToInt64(_lib.GetFunction("webui_get_int").Invoke(e));
        }

        public void ReturnString(IntPtr e, string s)
        {
            _lib.GetFunction("webui_return_string").Invoke(e, s);
        }

        // ------------------------------------------------------------------ file handler helpers

        public IntPtr Malloc(int size)
        {
            return (IntPtr)_lib.GetFunction("webui_malloc").Invoke(size);
        }

        public string GetMimeType(string path)
        {
            return (string)_lib.GetFunction("webui_get_mime_type").Invoke(path);
        }

        /// <summary>
        /// Dispatcher for the synchronous HTTP bridge (set before <see cref="Show"/>).
        /// </summary>
        public Func<string, object[], string> SyncDispatcher
        {
            get => _server.SyncDispatcher;
            set => _server.SyncDispatcher = value;
        }

        // ------------------------------------------------------------------ window ops

        public void SetIcon(string svg, string mimeType = "image/svg+xml")
        {
            _lib.GetFunction("webui_set_icon").Invoke(_window, svg, mimeType);
        }

        public void SetIconFile(string path)
        {
            _lib.GetFunction("webui_set_icon_file").Invoke(_window, path);
        }

        public void SetSize(int width, int height)
        {
            _width = width;
            _height = height;
            _lib.GetFunction("webui_set_size").Invoke(_window, (uint)width, (uint)height);
        }

        public void SetWidth(int width) => SetSize(width, _height);
        public void SetHeight(int height) => SetSize(_width, height);
        public int GetWidth() => _width;
        public int GetHeight() => _height;

        public void SetMinimumSize(int width, int height)
        {
            _lib.GetFunction("webui_set_minimum_size").Invoke(_window, (uint)width, (uint)height);
        }

        public void SetPosition(int x, int y)
        {
            _lib.GetFunction("webui_set_position").Invoke(_window, (uint)x, (uint)y);
        }

        public void Center() => _lib.GetFunction("webui_set_center").Invoke(_window);
        public void SetResizable(bool status) => _lib.GetFunction("webui_set_resizable").Invoke(_window, status);
        public void Minimize() => _lib.GetFunction("webui_minimize").Invoke(_window);
        public void Maximize() => _lib.GetFunction("webui_maximize").Invoke(_window);
        public void SetHidden(bool status) => _lib.GetFunction("webui_set_hide").Invoke(_window, status);

        // ------------------------------------------------------------------ close / signaling

        /// <summary>Programmatically request a close (notify JS, then close after the timeout).</summary>
        public void RequestClose() => BeginClose();

        /// <summary>Called by JS to abort a pending close.</summary>
        public void AbortClose()
        {
            lock (_closeSync)
            {
                _aborted = true;
                _closing = false;
                Timer t = _closeTimer;
                _closeTimer = null;
                t?.Dispose();
            }
        }

        private void BeginClose()
        {
            lock (_closeSync)
            {
                if (_closing)
                    return;
                _closing = true;
                _aborted = false;
            }

            try { RunScript("window.dispatchEvent(new CustomEvent('preon:closingwindow'))"); }
            catch { /* window may not be connected yet */ }

            CloseRequested?.Invoke(this, EventArgs.Empty);

            _closeTimer = new Timer(_ => OnCloseTimeout(), null, CloseTimeout, Timeout.Infinite);
        }

        private byte NativeCloseHandler(ulong window)
        {
            // WebView's native close event: always prevent it and drive the close
            // ourselves (after the JS abort grace period) so the `closingwindow`
            // signal has time to run.
            BeginClose();
            return 0; // false → prevent close
        }

        private void NativeEventsHandler(IntPtr e)
        {
            // WEBUI_EVENT_DISCONNECTED == 0. In system-browser mode the browser is
            // already gone, so this is a one-way cleanup signal (cannot be aborted).
            long eventType = (long)Marshal.ReadIntPtr(e, _eventTypeOffset);
            if (eventType == 0)
                CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void OnCloseTimeout()
        {
            lock (_closeSync)
            {
                if (_aborted)
                {
                    _closing = false;
                    return;
                }
            }
            try { _lib.GetFunction("webui_close").Invoke(_window); }
            catch { /* window may already be gone */ }
        }

        private void RunScript(string script)
        {
            _lib.GetFunction("webui_run").Invoke(_window, script);
        }

        // ------------------------------------------------------------------ lifecycle

        /// <summary>
        /// Creates a window, wires the bridge/file/close callbacks, applies the icon and
        /// initial size, and shows the given content (embedded HTML, a URL, a local file,
        /// or a local folder). Embedded WebView is tried first, falling back to the
        /// system browser. Blocks in <c>webui_wait()</c> until the window is closed.
        /// </summary>
        public void Show(string content, Action<IntPtr> bridgeCallback, int width = 0, int height = 0)
        {
            _window = Convert.ToInt64(_lib.GetFunction("webui_new_window").Invoke());

            if (width > 0 && height > 0)
            {
                _width = width;
                _height = height;
                _lib.GetFunction("webui_set_size").Invoke(_window, (uint)width, (uint)height);
            }

            // Icon (must be set before show).
            if (!string.IsNullOrEmpty(IconSvg))
                SetIcon(IconSvg);
            else if (!string.IsNullOrEmpty(IconFile))
                SetIconFile(IconFile);

            // Bridge: JS calls `window.bridge(...)`.
            _lib.GetFunction("webui_bind").Invoke(_window, "bridge", bridgeCallback);

            // All-events bind: catches browser-mode disconnects.
            _lib.GetFunction("webui_bind").Invoke(_window, "", (Action<IntPtr>)NativeEventsHandler);

            // Close handler (WebView mode only).
            _lib.GetFunction("webui_set_close_handler_wv").Invoke(_window, (CloseHandlerCallback)NativeCloseHandler);

            // Serve embedded resources from memory; unknown paths fall through to disk.
            _lib.GetFunction("webui_set_file_handler").Invoke(_window, (FileHandlerCallback)_server.Handle);

            bool shown;
            try
            {
                shown = Convert.ToBoolean(_lib.GetFunction("webui_show_wv").Invoke(_window, content));
            }
            catch (Exception)
            {
                shown = false;
            }

            if (!shown)
                shown = Convert.ToBoolean(_lib.GetFunction("webui_show").Invoke(_window, content));

            if (!shown)
                throw new InvalidOperationException(
                    "webui_show failed to open a window. " +
                    "Embedded WebView requires WebKitGTK (Linux) or WebView2 (Windows); " +
                    "the system-browser fallback also failed.");

            _lib.GetFunction("webui_wait").Invoke();
        }

        /// <summary>
        /// Headless smoke test of the FFI wiring: window creation, callback binding
        /// (delegate → libffi closure) for the bridge, all-events bind, the file handler
        /// and the close handler, plus the mime-type/icon/size symbols.
        /// </summary>
        public void SelfTest()
        {
            _window = Convert.ToInt64(_lib.GetFunction("webui_new_window").Invoke());
            if (_window <= 0)
                throw new InvalidOperationException("webui_new_window returned an invalid window id");

            long bindId = Convert.ToInt64(
                _lib.GetFunction("webui_bind").Invoke(_window, "bridge", (Action<IntPtr>)(_ => { })));
            if (bindId <= 0)
                throw new InvalidOperationException("webui_bind returned an invalid bind id");

            long allBindId = Convert.ToInt64(
                _lib.GetFunction("webui_bind").Invoke(_window, "", (Action<IntPtr>)NativeEventsHandler));
            if (allBindId <= 0)
                throw new InvalidOperationException("webui_bind(all-events) returned an invalid bind id");

            _lib.GetFunction("webui_set_close_handler_wv").Invoke(_window, (CloseHandlerCallback)NativeCloseHandler);
            _lib.GetFunction("webui_set_file_handler").Invoke(_window, (FileHandlerCallback)_server.Handle);

            string mime = GetMimeType("index.html");
            if (string.IsNullOrEmpty(mime))
                throw new InvalidOperationException("webui_get_mime_type returned null/empty");

            SetIcon("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");

            // Exercise the file handler logic directly (resource resolution → malloc
            // → marshalling). The reentrant FFI path itself only runs when WebUI
            // invokes the callback from a real request.
            IntPtr lenPtr = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                IntPtr resp = _server.Handle("/index.html", lenPtr);
                int length = Marshal.ReadInt32(lenPtr);
                if (resp == IntPtr.Zero || length <= 0)
                    throw new InvalidOperationException("file handler failed to serve index.html");

                // Exercise the synchronous HTTP bridge path (base64url request →
                // dispatch → HTTP body → result), used by `preon.Sync.*` in JS.
                SyncDispatcher = (m, a) =>
                    new ResultValue { error = false, value = m + (a?.Length ?? 0) }.Msgpack;

                var req = new BridgeRequest { m = "ping", args = new object[] { 1, 2 } };
                string reqB64 = Convert.ToBase64String(
                    MessagePackSerializer.Serialize(req, MessagePack.Resolvers.ContractlessStandardResolver.Options));
                string reqUrl = "/__preon_sync__/" + reqB64.Replace('+', '-').Replace('/', '_').TrimEnd('=');

                IntPtr syncResp = _server.Handle(reqUrl, lenPtr);
                int syncLen = Marshal.ReadInt32(lenPtr);
                if (syncResp == IntPtr.Zero || syncLen <= 0)
                    throw new InvalidOperationException("sync bridge failed to respond");

                byte[] httpBytes = new byte[syncLen];
                Marshal.Copy(syncResp, httpBytes, 0, syncLen);
                string http = Encoding.UTF8.GetString(httpBytes);
                string body = http.Substring(http.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4);

                var result = MessagePackSerializer.Deserialize<ResultValue>(
                    Convert.FromBase64String(body), MessagePack.Resolvers.ContractlessStandardResolver.Options);
                if (result.error || (string)result.value != "ping2")
                    throw new InvalidOperationException($"sync bridge returned unexpected result: {result.value}");
            }
            finally
            {
                Marshal.FreeHGlobal(lenPtr);
            }

            Console.WriteLine($"preon selftest OK: window={_window}, bind={bindId}, all-events={allBindId}, mime={mime}");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _closeTimer?.Dispose(); } catch { }

            try
            {
                if (_window != 0)
                    _lib.GetFunction("webui_destroy").Invoke(_window);
                _lib.GetFunction("webui_clean").Invoke();
            }
            catch
            {
                // Best-effort native cleanup; the process is exiting anyway.
            }

            _lib.Dispose();
        }
    }
}
