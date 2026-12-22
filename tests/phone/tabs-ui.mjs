// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { spawn } from "node:child_process";
import { readFileSync, mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
import { dirname } from "node:path";
const [csv, S] = process.argv.slice(2);
const shots = S + "/tabshots", dl = S + "/dl9", profile = S + "/edge-profile9";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = S + "/appcopy";
let server = spawn(process.execPath, [APP + "/serve.mjs", "8129"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9359", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 40000);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9359/json/version")).json(); } catch {} }
const ws = new WebSocket(ver.webSocketDebuggerUrl); await new Promise(r => ws.onopen = r);
let id = 0; const wait = new Map(), problems = [];
ws.onmessage = m => { const d = JSON.parse(m.data);
  if (d.id) { const [a, b] = wait.get(d.id); wait.delete(d.id); d.error ? b(new Error(JSON.stringify(d.error))) : a(d.result); }
  else if (d.method === "Runtime.exceptionThrown") problems.push(d.params.exceptionDetails.exception?.description ?? d.params.exceptionDetails.text);
  else if (d.method === "Page.javascriptDialogOpening") { dialogs.push(d.params.message); send("Page.handleJavaScriptDialog", { accept: true }, d.sessionId); } };
const dialogs = [];
const send = (method, params = {}, sessionId) => new Promise((a, b) => { wait.set(++id, [a, b]); ws.send(JSON.stringify({ id, method, params, sessionId })); });

const { browserContextId } = await send("Target.createBrowserContext"); // both tabs share their data
async function device(dark) {
  await send("Browser.setDownloadBehavior", { behavior: "allow", downloadPath: dl.replaceAll("/", "\\"), browserContextId });
  const { targetId } = await send("Target.createTarget", { url: "about:blank", browserContextId });
  const { sessionId: s } = await send("Target.attachToTarget", { targetId, flatten: true });
  for (const d of ["Page", "Runtime", "DOM", "Network"]) await send(d + ".enable", {}, s);
  await send("Emulation.setDeviceMetricsOverride", { width: 390, height: 800, deviceScaleFactor: 1, mobile: false }, s);
  await send("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: dark ? "dark" : "light" }] }, s);
  await send("Page.addScriptToEvaluateOnNewDocument", { source: "Object.defineProperty(navigator,'language',{value:'en-US'})" }, s);
  const js = async e => { const r = await send("Runtime.evaluate", { expression: e, awaitPromise: true, returnByValue: true, userGesture: true }, s); if (r.exceptionDetails) throw new Error(e + " -> " + (r.exceptionDetails.exception?.description ?? r.exceptionDetails.text)); return r.result.value; };
  return { s, js,
    go: async () => { await send("Page.navigate", { url: "http://localhost:8129/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    click: async t => { const ok = await js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'')===${JSON.stringify(t)})??[...document.querySelectorAll('#view button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));b?.click();return !!b})()`); if (!ok) throw new Error("no button " + t); await sleep(250); },
    type: (sel, v) => js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}

const core = await import("file:///" + APP + "/core.js"), PASSWORD = "test-password-123";
const until = async f => { for (let i = 0; i < 40; i++) { if (await f()) return true; await sleep(150); } return false; };
const add = async (d, amount) => { await d.click("Add"); await d.type("#amount", amount); await d.click("Lebensmittel"); await d.click("Save"); };
const stored = d => d.js(`new Promise(ok => { const r = indexedDB.open("money"); r.onsuccess = () => { const tx = r.result.transaction(["entries", "meta"]), e = tx.objectStore("entries").getAll(), m = tx.objectStore("meta").get("meta");
  tx.oncomplete = () => { r.result.close(); ok({ cents: e.result.map(x => x.cents), count: e.result.length, deleted: Object.keys(m.result.deleted).length, changes: m.result.changes }); }; }; })`);
try {
  const a = await device(false), b = await device(true); await a.go(); await a.file("Import AndroMoney CSV", csv); await b.go();
  const start = await stored(a), has = async (...cents) => { const s = await stored(a); return cents.every(c => s.cents.includes(c)); };
  await add(a, "7771.01"); await b.click("History"); check("the other tab shows a new entry", await until(async () => /7[.,]771[.,]01/.test(await b.text())), (await b.text()).slice(0, 300));
  // a file is merged in one tab while the other one saves
  const extra = { id: "from-file", n: 1, date: "2026-12-01", time: "", cents: 777202, category: "Lebensmittel", subcategory: "", from: "Test", to: "", note: "", modified: "2026-12-01T00:00:00.000Z" };
  writeFileSync(dl + "/other.moneyapp", await core.encryptBackup(core.bundle("EUR", [extra], {}), await core.deriveKey(PASSWORD)));
  await b.click("Backup"); await b.file("Restore a backup", dl + "/other.moneyapp"); await b.type("#open-password", PASSWORD); await b.click("Open"); await until(async () => /Merge into this app/.test(await b.text()));
  await add(a, "7773.03"); await b.click("Merge into this app"); await until(() => has(777202)); await sleep(300);
  check("merging keeps what the other tab saved", await has(777101, 777202, 777303), JSON.stringify(await stored(a)).slice(-200));
  let s = await stored(a); const before = s.changes;
  await Promise.all([(async () => { for (const x of ["1", "2", "3"]) await add(a, x); })(), (async () => { for (const x of ["4", "5", "6"]) await add(b, x); })()]); await sleep(500);
  s = await stored(a); check("entries saved in both tabs at once", s.count === start.count + 9 && s.changes === before + 6, JSON.stringify([s.count - start.count, s.changes - before]));
  await a.click("History"); await a.click("7773") .catch(() => {}); await a.js("[...document.querySelectorAll('#view button')].find(b => /7[.,]773[.,]03/.test(b.innerText))?.click()"); await sleep(300); await a.click("Delete"); await sleep(400); await add(b, "8"); await sleep(400);
  s = await stored(a); check("a deletion is remembered after a change in the other tab", s.deleted === start.deleted + 1 && !s.cents.includes(777303), JSON.stringify([s.deleted, s.cents.includes(777303)]));
  await b.click("Add"); await b.type("#amount", "55"); await add(a, "9"); await sleep(400); check("half-typed entry in the other tab stays", await b.js("document.querySelector('#amount').value") === "55");
  check("no script errors", problems.length === 0, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL", e.message, problems); }
console.log("failures", fails); stop(fails);
