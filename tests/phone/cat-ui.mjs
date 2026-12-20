// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
const [csv, S] = process.argv.slice(2);
const shots = S + "/uishots", dl = S + "/dlc", profile = S + "/edge-profile-c";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
let server = spawn(process.execPath, [APP + "/serve.mjs", "8144"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9344", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 75000);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9344/json/version")).json(); } catch {} }
const ws = new WebSocket(ver.webSocketDebuggerUrl); await new Promise(r => ws.onopen = r);
let id = 0; const wait = new Map(), problems = [];
ws.onmessage = m => { const d = JSON.parse(m.data);
  if (d.id) { const [a, b] = wait.get(d.id); wait.delete(d.id); d.error ? b(new Error(JSON.stringify(d.error))) : a(d.result); }
  else if (d.method === "Runtime.exceptionThrown") problems.push(d.params.exceptionDetails.exception?.description ?? d.params.exceptionDetails.text);
  else if (d.method === "Page.javascriptDialogOpening") { dialogs.push(d.params.message); send("Page.handleJavaScriptDialog", { accept: true }, d.sessionId); } };
const dialogs = [];
const send = (method, params = {}, sessionId) => new Promise((a, b) => { wait.set(++id, [a, b]); ws.send(JSON.stringify({ id, method, params, sessionId })); });

async function device(dark) {
  const { browserContextId } = await send("Target.createBrowserContext");
  await send("Browser.setDownloadBehavior", { behavior: "allow", downloadPath: dl.replaceAll("/", "\\"), browserContextId });
  const { targetId } = await send("Target.createTarget", { url: "about:blank", browserContextId });
  const { sessionId: s } = await send("Target.attachToTarget", { targetId, flatten: true });
  for (const d of ["Page", "Runtime", "DOM", "Network"]) await send(d + ".enable", {}, s);
  await send("Emulation.setDeviceMetricsOverride", { width: 390, height: 800, deviceScaleFactor: 1, mobile: false }, s);
  await send("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: dark ? "dark" : "light" }] }, s);
  await send("Page.addScriptToEvaluateOnNewDocument", { source: "Object.defineProperty(navigator,'language',{value:'en-US'})" }, s);
  const js = async e => { const r = await send("Runtime.evaluate", { expression: e, awaitPromise: true, returnByValue: true, userGesture: true }, s); if (r.exceptionDetails) throw new Error(e + " -> " + (r.exceptionDetails.exception?.description ?? r.exceptionDetails.text)); return r.result.value; };
  return { s, js,
    go: async () => { await send("Page.navigate", { url: "http://localhost:8144/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    click: async t => { const ok = await js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'')===${JSON.stringify(t)})??[...document.querySelectorAll('#view button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));b?.click();return !!b})()`); if (!ok) throw new Error("no button " + t); await sleep(250); },
    type: (sel, v) => js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}
try {
  const a = await device(false); await a.go(); await a.file("Restore a backup", S + "/shots/c.moneyapp.changed"); await a.type("#open-password", "test-password-123"); await a.click("Open"); await sleep(1200); await a.click("Restore this backup"); await sleep(1500);
  await a.click("Backup"); await a.type("#language", "en"); await sleep(300); check("language kept", await a.js("document.querySelector('#language').value") === "en"); await a.shot("c1-backup");
  await a.click("Add"); let t = await a.text(); check("chips in English", /Groceries/.test(t) && !/Lebensmittel/.test(t), t); await a.shot("c2-add");
  const opts = () => a.js("[...document.querySelector('#f-category').options].map(o=>o.text).join('|')"); let o = await opts();
  check("options", /Food/.test(o) && /Korrektur|Correction/.test(o) && !/Sports/.test(o) && /Investments/.test(o), o);
  await a.type("#amount", "4"); await a.type("#f-category", "Essen und Trinken"); await a.type("#f-subcategory", "\n"); await a.type("#f-subcategory", "Groceries"); await a.type("#f-note", "phone-cat"); await a.click("Save"); await sleep(400);
  const entry = n => a.js(`new Promise(r=>{const q=indexedDB.open('money');q.onsuccess=()=>{const g=q.result.transaction('entries').objectStore('entries').getAll();g.onsuccess=()=>r(g.result.find(e=>e.note==='${n}'))}})`);
  let e = await entry("phone-cat"); check("typed English name finds the category", e?.category === "Essen und Trinken" && e?.subcategory === "Lebensmittel", JSON.stringify(e));
  await a.click("Accounts"); const card = () => a.js("[...document.querySelectorAll('#view .card')][1].innerText"); const before = await card();
  await a.click("Add"); await a.type("#amount", "9"); await a.type("#f-category", "Korrektur"); await a.type("#f-note", "phone-fix"); await a.click("Save"); await sleep(400); await a.click("Accounts");
  check("correction is no expense", (await entry("phone-fix"))?.category === "Korrektur" && before === await card(), await card());
  await a.click("Reports"); t = await a.text(); check("report in English", /Food/.test(t) && !/Essen und Trinken/.test(t), t); await a.click("Food"); await a.shot("c3-report"); await a.js("document.querySelector('.bar.inner').click()"); await sleep(300);
  check("entries behind a bar", !/^0 entries/m.test(await a.text()), await a.text()); await a.shot("c4-history");
  await a.click("Backup"); await a.type("#language", ""); await a.click("Reports"); check("original names again", /Essen und Trinken/.test(await a.text()));
  await a.go(); await a.click("Add"); check("survives a restart", (await opts()).includes("Korrektur"));
} catch (x) { check("threw " + x.stack, false); }
check("no script errors", problems.length === 0, problems.join("\n")); console.log("failures", fails); stop(fails ? 1 : 0);
