// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
const [csv, S] = process.argv.slice(2);
const shots = S + "/uishots", dl = S + "/dli", profile = S + "/edge-profile-i";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
let server = spawn(process.execPath, [APP + "/serve.mjs", "8147"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9347", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 75000);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9347/json/version")).json(); } catch {} }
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
    go: async () => { await send("Page.navigate", { url: "http://localhost:8147/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    click: async t => { const ok = await js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'')===${JSON.stringify(t)})??[...document.querySelectorAll('#view button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));b?.click();return !!b})()`); if (!ok) throw new Error("no button " + t); await sleep(250); },
    type: (sel, v) => js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}
try {
  const a = await device(false); await a.go(); await a.file("Restore a backup", S + "/shots/r.moneyapp.records"); await a.type("#open-password", "test-password-123"); await a.click("Open"); await sleep(1200); await a.click("Restore this backup"); await sleep(1500);
  const held = () => a.js(`new Promise(r=>{const q=indexedDB.open('money');q.onsuccess=()=>{const g=q.result.transaction('meta').objectStore('meta').get('meta');g.onsuccess=()=>r(Object.keys(g.result.investments??{}).length)}})`);
  const n = await held(); check("phone keeps the records", n > 100, n);
  await a.click("Add"); await a.type("#amount", "4"); await a.type("#f-category", "Essen und Trinken"); await a.type("#f-note", "phone-rec"); await a.click("Save"); await sleep(500); check("entry saved", await a.js(`new Promise(r=>{const q=indexedDB.open('money');q.onsuccess=()=>{const g=q.result.transaction('entries').objectStore('entries').getAll();g.onsuccess=()=>r(g.result.some(e=>e.note==='phone-rec'))}})`)); check("still there after an entry", await held() === n);
  await a.click("Reports"); await a.js("document.querySelector('[aria-label=Earlier]').click()"); await sleep(200); let t = await a.text(); check("expenses first", /Expenses by category/.test(t) && /Expenses, last 12 months/.test(t), t);
  const num = x => Number(x.replace(/[^0-9,]/g, "").replace(",", ".")), topic = async n => { await a.js(`document.querySelectorAll('#topics button')[${n}].click()`); await sleep(250); };
  await topic(1); t = await a.text(); check("income page", /Income by category/.test(t) && /Income, last 12 months/.test(t) && !/Expenses by category/.test(t), t);
  const total = num(/Income\s+([\d.,]+)/.exec(t)[1]), parts = await a.js("[...document.querySelectorAll('.bar:not(.inner) .num')].map(x=>x.innerText)"); check("income categories add up", Math.abs(parts.reduce((x, y) => x + num(y), 0) - total) <= parts.length, parts + " / " + total); await a.js("document.querySelector('.bar').click()"); await sleep(200); await a.shot("j1-income");
  await a.js("document.querySelector('.bar.inner').click()"); await sleep(300); check("income entries in the history", !/^0 entries/m.test(await a.text()) && (await a.js("[...document.querySelectorAll('#view .row .num')].every(x=>x.innerText.startsWith('+'))")), await a.text()); await a.click("Reports"); check("income stays chosen", /Income by category/.test(await a.text()));
  await topic(2); t = await a.text(); check("saved", /Saved, last 12 months/.test(t) && !/by category/.test(t), t); await a.shot("j2-saved"); await a.click("Year"); await sleep(200); check("saved by year", (await a.text()).includes(`Saved by month in ${new Date().getFullYear()}`)); await a.js("document.querySelector('[aria-label=Earlier]').click()"); await sleep(200); await a.shot("j3-year");
  const b = await device(true); await b.go(); await b.file("Restore a backup", S + "/shots/r.moneyapp.records"); await b.type("#open-password", "test-password-123"); await b.click("Open"); await sleep(1200); await b.click("Restore this backup"); await sleep(1500); await b.click("Add"); await b.type("#amount", "99999"); await b.click("Lebensmittel"); await b.click("Save"); await b.click("Reports"); check("hint in a running month", /not over yet/.test(await b.text())); await b.js("document.querySelectorAll('#topics button')[2].click()"); await sleep(6200); await b.shot("j4-dark");
} catch (x) { check("threw " + x.stack, false); }
check("no script errors", problems.length === 0, problems.join("\n")); console.log("failures", fails); stop(fails ? 1 : 0);
