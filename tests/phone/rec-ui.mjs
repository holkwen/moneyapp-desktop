// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync, readFileSync } from "node:fs";
const [csv, S] = process.argv.slice(2);
const shots = S + "/uishots", dl = S + "/dlr", profile = S + "/edge-profile-r";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
const VERSION = /VERSION = "(.*?)"/.exec(readFileSync(APP + "/sw.js", "utf8"))[1];
let server = spawn(process.execPath, [APP + "/serve.mjs", "8146"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9346", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 75000);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9346/json/version")).json(); } catch {} }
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
    go: async () => { await send("Page.navigate", { url: "http://localhost:8146/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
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
  await a.go(); check("and after a restart", await held() === n);
  const set = async (id, v) => { await a.type("#t-" + id, v); await sleep(60); }, toast = () => a.js("document.querySelector('#toast').innerText"), chip = k => a.js(`document.querySelectorAll('.chips button')[${k}].click()`), save = async () => { await a.js("document.querySelector('#t-save').click()"); await sleep(400); };
  await a.click("Accounts"); await sleep(200); let t = await a.text(); check("wealth on the accounts page", /Total wealth/.test(t), t); await a.shot("i1-accounts"); await a.js("[...document.querySelectorAll('button.row')].find(b=>b.innerText.includes('Total wealth')).click()"); await sleep(300); t = await a.text(); check("investments page", /Gain/.test(t) && /Prices of 18.12.2026/.test(t) && /savings/.test(t), t); await a.shot("i2-investments");
  await a.click("New trade"); await a.shot("i3-empty"); await save(); check("empty refused", /Choose a security/.test(await toast())); await chip(0); await sleep(200); await a.shot("i4-plan"); await save(); check("estimate asks first", /estimate/.test(await toast()), await toast()); await set("shares", "2,8"); await save(); check("plan saved", /Trade saved/.test(await toast()), await toast()); check("one more record", await held() === n + 1);
  await a.click("New trade"); await a.type("#t-isin", "\n"); await sleep(100); await set("otherIsin", "us0378331006"); await set("otherName", "Apple"); await set("shares", "2"); await set("amount", "631,20"); await save(); check("mistyped ISIN refused", /ISIN/.test(await toast())); await set("otherIsin", "us0378331005"); await set("date", "2026-12-01"); await save(); check("covered day refused", /already covers/.test(await toast()), await toast()); await set("date", await a.js("new Date().toLocaleDateString('sv')")); await a.shot("i5-new"); await save(); check("new security saved", /Apple/.test(await a.text()));
  await a.click("New trade"); await a.click("Sale"); await a.type("#t-isin", "US0378331005"); await sleep(100); await set("shares", "3"); await set("amount", "330"); await save(); check("cannot sell more than held", /hold only 2/.test(await toast()), await toast()); await set("shares", "0,5"); await set("amount", "165"); await set("tax", "3,50"); await save(); check("sale saved", /Trade saved/.test(await toast()), await toast()); await a.shot("i6-after");
  const row = async k => { await a.js(`[...document.querySelectorAll('button.row')].filter(b=>b.innerText.startsWith('Apple')&&b.innerText.includes(${JSON.stringify(k)})).at(-1).click()`); await sleep(250); };
  await row("Purchase"); await a.click("Delete trade"); await sleep(300); check("purchase of sold shares stays", /First delete/.test(await toast()), await toast()); await set("amount", "640,00"); await save(); check("change saved", /640,00/.test(await a.text()));
  await row("Sale ·"); await a.click("Delete trade"); await sleep(400); check("deleted", !/Sale ·/.test(await a.text())); await a.click("Undo"); await sleep(400); check("undo", /Sale ·/.test(await a.text()));
  await a.click("Backup"); t = await a.text(); await a.click(t.includes("Download a copy") ? "Download a copy" : "Save file"); await sleep(1500); const f = readdirSync(dl).find(x => x.endsWith(".moneyapp")); check("saved", !!f); if (f) renameSync(dl + "/" + f, S + "/shots/r-phone.moneyapp"); await a.click("About and privacy"); await sleep(500); check("version", (await a.text()).includes("" + VERSION));
  const b = await device(true); await b.go(); await b.file("Restore a backup", S + "/shots/r-phone.moneyapp"); await b.type("#open-password", "test-password-123"); await b.click("Open"); await sleep(1200); await b.click("Restore this backup"); await sleep(1500); await b.click("Accounts"); await b.js("[...document.querySelectorAll('button.row')].find(b=>b.innerText.includes('Total wealth')).click()"); await sleep(300); await b.shot("i7-dark");
} catch (x) { check("threw " + x.stack, false); }
check("no script errors", problems.length === 0, problems.join("\n")); console.log("failures", fails); stop(fails ? 1 : 0);
