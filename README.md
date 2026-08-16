# preon

A single-file generic .NET bridge over [WebUI](https://webui.me), driven through
[FfiSharp](https://github.com) (libffi) — no P/Invoke codegen, no native
compilation in the .NET project.

It exposes generic JavaScript → .NET reflection calls for a
webview application, but instead of WebView2 it uses WebUI as the webview layer,
loaded dynamically through FfiSharp.

## How it is packaged

The build produces a **single self-contained executable**:

- **Managed assemblies** (`FfiSharp.dll`, `MessagePack.dll`, and their
  `netstandard2.0` dependencies) are embedded by **Fody Costura**.
- **Native binaries** are vendored under `native/<rid>/` and embedded as
  `EmbeddedResource` entries, then extracted to a temp directory at startup:
  - `native/linux-x64/libwebui-2.so`, `native/linux-x64/libffi.so.8`
  - `native/win-x64/libwebui-2.dll`, `native/win-x64/libffi-8.dll`
  - `native/win-x86/libffi-8.dll`
- The restricted `webui.min.h` header (consumed by FfiSharp at runtime) is also
  embedded and extracted alongside the natives.

### Native binaries — upstream sources

The vendored native libraries are unmodified builds from their public upstream
repositories:

- **WebUI** — https://webui.me / https://github.com/webui-dev/webui (MIT)
  - `libwebui-2.so` is a Linux x64 shared build; `libwebui-2.dll` is a Windows
    x64 mingw build.
- **libffi** — https://github.com/libffi/libffi (MIT)
  - `libffi.so.8` (Linux x64), `libffi-8.dll` (Windows x64 and x86).

To refresh them, rebuild upstream and copy the artifacts into `native/<rid>/`
(the logical resource names in `preon.csproj` must stay the same).

## Build

```bash
# Linux / .NET 8
dotnet build -f net8.0

# .NET Framework 4.8 (Windows-only runtime)
dotnet build -f net48
```

The JS bridge bundle (`jsbootstrap/dist/preon.js`) is embedded. To regenerate it:

```bash
cd jsbootstrap
npm install
npm run build
```

## Run

```bash
dotnet run -f net8.0              # serves the embedded demo page (from memory)
dotnet run -f net8.0 -- -folder /path/to/site
dotnet run -f net8.0 -- -file /path/to/page.html
dotnet run -f net8.0 -- -size 1280x800
dotnet run -f net8.0 -- -iconfile icon.svg    # runtime titlebar icon (svg/png)
dotnet run -f net8.0 -- -closetimeout 3000    # ms before force-close after close request
dotnet run -f net8.0 -- -debug
dotnet run -f net8.0 -- -selftest             # headless FFI smoke test (no window)
```

The window is shown with an embedded WebView when available, falling back to the
system browser otherwise.

### Repack mode (`-add` / `-icon` / `-out`)

Generate a new app with extra embedded resources and/or an Explorer icon, mirroring
wion's build mode:

```bash
preon -add index.html -add script.js -out myapp        # embed files + rename
preon -add index.html -icon app.ico -out myapp         # + Windows PE icon
preon -icon app.ico -out myapp -debug                  # + validate the icon
```

- **net48**: rewrites the single `myapp.exe` in place.
- **net8.0**: produces `myapp`/`myapp.exe` + `myapp.dll` + `myapp.runtimeconfig.json`
  + `myapp.deps.json` (the apphost's embedded DLL name is patched so the renamed
  apphost loads the repacked `myapp.dll`).
- `-icon <file.ico>` injects `RT_ICON`/`RT_GROUP_ICON` native PE resources
  (Windows only). A `.svg`/`.png` titlebar icon is separate — use `-iconfile` or
  `-add app_icon.svg`.

## Serving model

The bundled `index.html`, `preon.js` and any `-add`'ed resources are served **straight
from embedded resources** through WebUI's custom file handler — nothing is extracted
to disk. Unknown paths fall through to the `-folder`/`-file` root, so both modes
coexist.

## Close / signaling

Closing the WebView window dispatches a `preon:closingwindow` event on `window` and
waits `CloseTimeout` (default 1000 ms) before actually closing. JS can abort the
close by calling `preon.abortclose()`:

```js
window.addEventListener('preon:closingwindow', async () => {
  if (await needToSave()) await save();
  preon.abortclose(); // keep the window open
});
```

In system-browser mode the browser is already gone on disconnect, so the close is a
one-way cleanup signal (cannot be aborted).

## JS API

Each `.csharp*` call returns `{ error: boolean, value: any }`. There are **two
flavors**, matching wion:

- **Async** (promise-returning): `csharpstaticasync`, `csharpnewasync`, `csharpasync`,
  `csharpgetasync`, `csharpsetasync`, `csharpdllasync`, `csharpremoveasync`,
  `csharpresourcereadasync`, `csharpresourceextractasync`, `getmainwindowidasync`.
- **Sync** (blocking, returns the value directly): `csharpstatic`, `csharpnew`,
  `csharp`, `csharpget`, `csharpset`, `csharpdll`, `csharpremove`,
  `csharpresourceread`, `csharpresourceextract`, `getmainwindowid`.

```js
// async
await preon.csharpstaticasync(null, "System.Environment", "GetEnvironmentVariable", ["HOME"]);

// sync — usable inside constructors where `await` is not allowed
const obj = preon.csharpnew(null, "System.Text.StringBuilder", []);
preon.csharp(obj.value, "Append", ["Hello"]);
```

> **How sync works:** WebUI's WebSocket bridge is inherently asynchronous, so the sync
> functions use a blocking `XMLHttpRequest` to a `/__preon_sync__/…` route served by
> the C# file handler, which dispatches the reflection call on the server thread and
> returns the result. Caveats: it blocks the page's main thread while the call is in
> flight, and the payload is carried in the URL (base64url), so keep sync arguments
> small. Prefer the async variants in normal (non-constructor) code.

`asobject` (optional, default `false`) stores the result internally and returns its
id instead of serializing it — useful for objects that cannot be serialized to JS.

Friendly-name maps mirror wion exactly (`Async` → promises, `Sync` → blocking):

```js
await preon.Async.StaticCall(null, "System.Environment", "GetEnvironmentVariable", ["HOME"]);
const r = preon.Sync.Call(objId, "MethodName", [arg1]); // blocking
```

Window helpers: `setFormWidth`, `getFormWidth`, `setFormHeight`, `getFormHeight`,
`setFormSize`, `setMinimumSize`, `setPosition`, `center`, `setResizable`, `minimize`,
`maximize`, `setHidden`, `setIcon`, `setIconFile`, `setformtitle`.

Also available: `getArguments`, `close`, `abortclose`, `pack`, `unpack`,
`base64ToArrayBuffer`, `arrayBufferToBase64`.

## Runtime requirements

- **Linux**: GTK 3 and WebKitGTK (`libgtk-3-0`, `libwebkit2gtk-4.0-0`) for embedded
  WebView; the system-browser fallback needs only a browser.
- **Windows**: for embedded WebView, `WebView2Loader.dll` must be resolvable next to
  the extracted natives (not bundled here).
