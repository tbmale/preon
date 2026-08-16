using System;
using MessagePack;

namespace Preon
{
    /// <summary>
    /// The request envelope deserialized from JavaScript: a method selector plus a
    /// positional argument list, packed with MessagePack on the JS side.
    /// </summary>
    public class BridgeRequest
    {
        public string m;
        public object[] args;
    }

    /// <summary>
    /// The single WebUI callback bound as <c>"bridge"</c>. WebUI invokes it on its
    /// worker threads with a <c>webui_event_t*</c>; this reads the request string,
    /// dispatches to <see cref="BridgeRemoteObject"/>, and returns the result through
    /// <c>webui_return_string</c>.
    /// </summary>
    public sealed class Bridge
    {
        private readonly WebUiHost _host;
        private readonly BridgeRemoteObject _remote;

        public Bridge(WebUiHost host, BridgeRemoteObject remote)
        {
            _host = host;
            _remote = remote;
        }

        public void Handle(IntPtr e)
        {
            string response;
            try
            {
                string requestB64 = _host.GetString(e);
                byte[] requestBytes = Convert.FromBase64String(requestB64);
                BridgeRequest req = MessagePackSerializer.Deserialize<BridgeRequest>(
                    requestBytes, MessagePack.Resolvers.ContractlessStandardResolver.Options);
                response = Dispatch(req.m, req.args);
            }
            catch (Exception ex)
            {
                response = new ResultValue($"Bridge error: {ex.Message}\n{ex.StackTrace}").Msgpack;
            }

            try
            {
                _host.ReturnString(e, response);
            }
            catch
            {
                // The window may have closed mid-call; nothing sensible to do.
            }
        }

        /// <summary>
        /// Synchronously dispatches a method request and returns the base64 MessagePack
        /// result. Used by the HTTP sync bridge (see <see cref="EmbeddedFileServer"/>),
        /// which lets JS make blocking calls for use in constructors and other contexts
        /// where <c>await</c> is unavailable.
        /// </summary>
        public string Dispatch(string m, object[] a)
        {
            switch (m)
            {
                case "static":
                    return _remote.InvokeStatic(AsString(At(a, 0)), AsString(At(a, 1)), AsString(At(a, 2)), AsArray(At(a, 3)), AsBool(At(a, 4)));
                case "new":
                    return _remote.CreateObject(AsString(At(a, 0)), AsString(At(a, 1)), AsArray(At(a, 2)));
                case "call":
                    return _remote.InvokeObject(AsString(At(a, 0)), AsString(At(a, 1)), AsArray(At(a, 2)), AsBool(At(a, 3)));
                case "get":
                    return _remote.GetObjectProperty(AsString(At(a, 0)), AsString(At(a, 1)), AsString(At(a, 2)), AsBool(At(a, 3)));
                case "set":
                    return _remote.SetObjectProperty(AsString(At(a, 0)), AsString(At(a, 1)), AsString(At(a, 2)), At(a, 3));
                case "remove":
                    return _remote.Remove(AsString(At(a, 0)));
                case "dll":
                    return _remote.LoadDll(AsString(At(a, 0)));
                case "resourceread":
                    return _remote.ReadResource(AsString(At(a, 0)), AsString(At(a, 1)));
                case "resourceextract":
                    return _remote.ExtractResource(AsString(At(a, 0)), AsString(At(a, 1)), AsString(At(a, 2)));
                case "arguments":
                    return new ResultValue { error = false, value = _remote.Arguments }.Msgpack;
                case "getmainwindowid":
                    return new ResultValue { error = false, value = _host.Window.ToString() }.Msgpack;
                case "close":
                    _host.RequestClose();
                    return new ResultValue { error = false }.Msgpack;
                case "abortclose":
                    _host.AbortClose();
                    return new ResultValue { error = false }.Msgpack;
                case "setsize":
                    _host.SetSize(AsInt(At(a, 0)), AsInt(At(a, 1)));
                    return Ok();
                case "getsize":
                    return new ResultValue { error = false, value = new int[] { _host.GetWidth(), _host.GetHeight() } }.Msgpack;
                case "setwidth":
                    _host.SetWidth(AsInt(At(a, 0)));
                    return Ok();
                case "getwidth":
                    return new ResultValue { error = false, value = _host.GetWidth() }.Msgpack;
                case "setheight":
                    _host.SetHeight(AsInt(At(a, 0)));
                    return Ok();
                case "getheight":
                    return new ResultValue { error = false, value = _host.GetHeight() }.Msgpack;
                case "setminimumsize":
                    _host.SetMinimumSize(AsInt(At(a, 0)), AsInt(At(a, 1)));
                    return Ok();
                case "setposition":
                    _host.SetPosition(AsInt(At(a, 0)), AsInt(At(a, 1)));
                    return Ok();
                case "center":
                    _host.Center();
                    return Ok();
                case "setresizable":
                    _host.SetResizable(AsBool(At(a, 0)));
                    return Ok();
                case "minimize":
                    _host.Minimize();
                    return Ok();
                case "maximize":
                    _host.Maximize();
                    return Ok();
                case "sethidden":
                    _host.SetHidden(AsBool(At(a, 0)));
                    return Ok();
                case "seticon":
                    _host.SetIcon(AsString(At(a, 0)), AsString(At(a, 1)) ?? "image/svg+xml");
                    return Ok();
                case "seticonfile":
                    _host.SetIconFile(AsString(At(a, 0)));
                    return Ok();
                default:
                    return new ResultValue($"Unknown bridge method '{m}'.").Msgpack;
            }
        }

        private static string Ok() => new ResultValue { error = false, value = "" }.Msgpack;

        private static object At(object[] a, int i) => a != null && i < a.Length ? a[i] : null;
        private static string AsString(object o) => o?.ToString();
        private static object[] AsArray(object o) => o as object[];
        private static bool AsBool(object o) => o is bool b ? b : (o != null && Convert.ToBoolean(o));
        private static int AsInt(object o) => o == null ? 0 : Convert.ToInt32(o);
    }
}
