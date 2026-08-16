import { pack, unpack } from "msgpackr";

// ---------------------------------------------------------------------------
// base64 helpers (MessagePack bytes travel over WebUI's string-only channel).
// ---------------------------------------------------------------------------

function base64ToArrayBuffer(base64) {
  var binaryString = atob(base64);
  var bytes = new Uint8Array(binaryString.length);
  for (var i = 0; i < binaryString.length; i++) {
    bytes[i] = binaryString.charCodeAt(i);
  }
  return bytes.buffer;
}

function arrayBufferToBase64(ui8ar) {
  const bin = [];
  for (var i = 0; i < ui8ar.length; i++) {
    bin.push(String.fromCharCode(ui8ar[i]));
  }
  return btoa(bin.join(""));
}

// URL-safe variant (no + / =) for embedding the payload in the sync-bridge path.
function toBase64Url(base64) {
  return base64.replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

// ---------------------------------------------------------------------------
// Bridge plumbing
// ---------------------------------------------------------------------------

// WebUI's injected bridge creates `window.bridge(...)` asynchronously, after the
// WebSocket handshake delivers the binds list. Poll until it exists.
async function ensureBridge() {
  const start = Date.now();
  while (typeof window.bridge !== "function") {
    if (Date.now() - start > 10000) {
      throw new Error("preon: WebUI bridge (window.bridge) not available");
    }
    await new Promise((r) => setTimeout(r, 20));
  }
}

// Async path: WebSocket bridge (returns a promise).
async function callRemote(method, args) {
  await ensureBridge();
  const payload = pack({ m: method, args });
  const b64 = arrayBufferToBase64(payload);
  const resultB64 = await window.bridge(b64);
  return unpack(base64ToArrayBuffer(resultB64));
}

// Sync path: blocking XMLHttpRequest to the HTTP sync-bridge route served by the
// C# file handler. Returns the { error, value } envelope directly (no promise).
function callRemoteSync(method, args) {
  const payload = pack({ m: method, args });
  const url = "/__preon_sync__/" + toBase64Url(arrayBufferToBase64(payload));
  const xhr = new XMLHttpRequest();
  xhr.open("GET", url, false); // synchronous
  xhr.send(null);
  if (xhr.status !== 200) {
    throw new Error("preon sync bridge failed (HTTP " + xhr.status + ")");
  }
  return unpack(base64ToArrayBuffer(xhr.responseText));
}

// ---------------------------------------------------------------------------
// Async API (promise-returning)
// ---------------------------------------------------------------------------

async function csharpstaticasync(assname, classname, methodname, paras, asobject = false) {
  return await callRemote("static", [assname, classname, methodname, paras, asobject]);
}

async function csharpnewasync(assname, classname, paras) {
  return await callRemote("new", [assname, classname, paras]);
}

async function csharpasync(objectname, methodname, paras, asobject = false) {
  return await callRemote("call", [objectname, methodname, paras, asobject]);
}

async function csharpgetasync(assname, classorobjectname, propname, asobject = false) {
  return await callRemote("get", [assname, classorobjectname, propname, asobject]);
}

async function csharpsetasync(assname, classorobjectname, propname, value) {
  return await callRemote("set", [assname, classorobjectname, propname, value]);
}

async function csharpremoveasync(objref) {
  return await callRemote("remove", [objref]);
}

async function csharpdllasync(dllpath) {
  return await callRemote("dll", [dllpath]);
}

async function csharpresourcereadasync(resname, assname = null) {
  return await callRemote("resourceread", [resname, assname]);
}

async function csharpresourceextractasync(resname, path, assname = null) {
  return await callRemote("resourceextract", [resname, path, assname]);
}

async function getmainwindowidasync() {
  const r = await callRemote("getmainwindowid", []);
  return r.value;
}

// ---------------------------------------------------------------------------
// Sync API (blocking, returns { error, value } directly — usable in constructors)
// ---------------------------------------------------------------------------

function csharpstatic(assname, classname, methodname, paras, asobject = false) {
  return callRemoteSync("static", [assname, classname, methodname, paras, asobject]);
}

function csharpnew(assname, classname, paras) {
  return callRemoteSync("new", [assname, classname, paras]);
}

function csharp(objectname, methodname, paras, asobject = false) {
  return callRemoteSync("call", [objectname, methodname, paras, asobject]);
}

function csharpget(assname, classorobjectname, propname, asobject = false) {
  return callRemoteSync("get", [assname, classorobjectname, propname, asobject]);
}

function csharpset(assname, classorobjectname, propname, value) {
  return callRemoteSync("set", [assname, classorobjectname, propname, value]);
}

function csharpremove(objref) {
  return callRemoteSync("remove", [objref]);
}

function csharpdll(dllpath) {
  return callRemoteSync("dll", [dllpath]);
}

function csharpresourceread(resname, assname = null) {
  return callRemoteSync("resourceread", [resname, assname]);
}

function csharpresourceextract(resname, path, assname = null) {
  return callRemoteSync("resourceextract", [resname, path, assname]);
}

function getmainwindowid() {
  return callRemoteSync("getmainwindowid", []).value;
}

// ---------------------------------------------------------------------------
// Window / process helpers (async, fire-and-forget or promise-based)
// ---------------------------------------------------------------------------

/** The command-line arguments passed to the preon executable. */
async function getArguments() {
  const r = await callRemote("arguments", []);
  return r.value;
}

/** Programmatically request a close (dispatches `preon:closingwindow`, then closes). */
async function close() {
  return await callRemote("close", []);
}

/** Abort a pending close (see the `preon:closingwindow` event). */
async function abortclose() {
  return await callRemote("abortclose", []);
}

/** Set the window/page title (WebUI has no C title setter; this uses document.title). */
function setformtitle(title) {
  document.title = title;
}

async function setFormWidth(w) { return await callRemote("setwidth", [w]); }
async function getFormWidth() { return (await callRemote("getwidth", [])).value; }
async function setFormHeight(h) { return await callRemote("setheight", [h]); }
async function getFormHeight() { return (await callRemote("getheight", [])).value; }
async function setFormSize(w, h) { return await callRemote("setsize", [w, h]); }
async function setMinimumSize(w, h) { return await callRemote("setminimumsize", [w, h]); }
async function setPosition(x, y) { return await callRemote("setposition", [x, y]); }
async function center() { return await callRemote("center", []); }
async function setResizable(status) { return await callRemote("setresizable", [status]); }
async function minimize() { return await callRemote("minimize", []); }
async function maximize() { return await callRemote("maximize", []); }
async function setHidden(status) { return await callRemote("sethidden", [status]); }
async function setIcon(svg, mimeType = "image/svg+xml") { return await callRemote("seticon", [svg, mimeType]); }
async function setIconFile(path) { return await callRemote("seticonfile", [path]); }

// ---------------------------------------------------------------------------
// Friendly-name maps (Async → promises, Sync → blocking values)
// ---------------------------------------------------------------------------

const Async = {
  StaticCall: csharpstaticasync,
  Call: csharpasync,
  New: csharpnewasync,
  LoadDll: csharpdllasync,
  Set: csharpsetasync,
  Get: csharpgetasync,
  Remove: csharpremoveasync,
  ReadResource: csharpresourcereadasync,
  ExtractResource: csharpresourceextractasync,
  GetMainWindowID: getmainwindowidasync,
};

const Sync = {
  StaticCall: csharpstatic,
  Call: csharp,
  New: csharpnew,
  LoadDll: csharpdll,
  Set: csharpset,
  Get: csharpget,
  Remove: csharpremove,
  ReadResource: csharpresourceread,
  ExtractResource: csharpresourceextract,
  GetMainWindowID: getmainwindowid,
};

export { Async, Sync };
export {
  pack,
  unpack,
  base64ToArrayBuffer,
  arrayBufferToBase64,
  // async
  csharpstaticasync,
  csharpnewasync,
  csharpasync,
  csharpgetasync,
  csharpsetasync,
  csharpremoveasync,
  csharpdllasync,
  csharpresourcereadasync,
  csharpresourceextractasync,
  getmainwindowidasync,
  // sync
  csharpstatic,
  csharpnew,
  csharp,
  csharpget,
  csharpset,
  csharpremove,
  csharpdll,
  csharpresourceread,
  csharpresourceextract,
  getmainwindowid,
  // window / process
  getArguments,
  close,
  abortclose,
  setformtitle,
  setFormWidth,
  getFormWidth,
  setFormHeight,
  getFormHeight,
  setFormSize,
  setMinimumSize,
  setPosition,
  center,
  setResizable,
  minimize,
  maximize,
  setHidden,
  setIcon,
  setIconFile,
};
