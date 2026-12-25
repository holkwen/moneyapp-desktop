// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { actions, SLOW } from "./page.mjs";
import { spawn } from "node:child_process";
import { readFileSync, mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
import { dirname } from "node:path";
const [csv, S] = process.argv.slice(2);
const total = JSON.parse(readFileSync(dirname(csv) + "/expected.json", "utf8")).total.toFixed(2).replace(".", ",").replace(/\B(?=(\d{3})+,)/g, ".");
const shots = S + "/updshots", dl = S + "/dl3", profile = S + "/edge-profile3";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = S + "/appcopy";
let server = spawn(process.execPath, [APP + "/serve.mjs", "8125"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9335", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 60000 * SLOW);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9335/json/version")).json(); } catch {} }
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
    go: async () => { await send("Page.navigate", { url: "http://localhost:8125/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    ...actions(js),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}

const release = n => { const p = APP + "/sw.js"; writeFileSync(p, readFileSync(p, "utf8").replace(/"money-\d+"/, `"money-${n}"`)); const q = APP + "/app.css"; writeFileSync(q, readFileSync(q, "utf8") + `\n/* ${n} */`); };
try {
  const a = await device(false); await a.go(); await a.file("Import AndroMoney CSV", csv); check("no update offered on first visit", !/new version/.test(await a.text()));
  await a.js("navigator.serviceWorker.ready.then(() => true)"); await a.go(); await a.click("Add"); await a.type("#amount", "9"); release(101); await a.js("document.dispatchEvent(new Event('visibilitychange'))"); for (let i = 0; i < 50 && !await a.js("caches.keys().then(k => k.includes('money-101') && !k.some(x => x !== 'money-101' && x.startsWith('money-')))"); i++) await sleep(200); await sleep(500);
  check("half-typed entry survives an update", (await a.js("document.querySelector('#amount').value")) === "9");
  for (const tab of ["Add", "History", "Reports", "Accounts", "Backup"]) { await a.click(tab); check("update offered under " + tab, /new version of the app is ready/.test(await a.text())); if (tab === "Accounts") await a.shot("1-update"); }
  check("notice fits above the tabs", await a.js("(() => { const u = document.querySelector('#update').getBoundingClientRect(), n = document.querySelector('#nav').getBoundingClientRect(); return u.height >= 40 && u.height < 80 && Math.abs(u.bottom - n.top) < 1 && n.bottom <= innerHeight; })()"));
  const page = () => a.js("document.querySelector('#nav [aria-current=page]')?.innerText.replace(/\\d.*/s, '').trim()");
  await a.type("#start-page", "accounts"); await sleep(400); await a.shot("2-start-page");
  await a.click("A new version"); await sleep(1500); check("no empty strip without an update", await a.js("document.querySelector('#update').offsetHeight") === 0); check("starts with the chosen page", await page() === "Accounts", await page()); check("reminders show on the start page", /not backed up/.test(await a.text())); await a.shot("3-start-accounts");
  await a.click("Backup"); await a.type("#start-page", "history"); await sleep(400); await a.go(); check("starts with the history", await page() === "History" && /not backed up/.test(await a.text()), await page()); await a.click("Backup"); await a.type("#start-page", "reports"); await sleep(400); await a.go(); check("starts with the reports", await page() === "Reports" && /not backed up/.test(await a.text()), await page()); await a.click("Backup"); await a.type("#start-page", "add"); await sleep(400); await a.go(); check("starts with Add again", await page() === "Add", await page());
  check("data kept after update", (await a.click("Accounts"), await a.text()).includes(total));
  await a.click("Backup"); check("offer gone", !/new version/.test(await a.text())); await a.click("About and privacy"); await sleep(400); check("new version runs", /Version: money-101/.test(await a.text()), await a.text());
  release(102); await a.go(); for (let i = 0; i < 50 && !await a.js("caches.keys().then(k => k.includes('money-102') && !k.includes('money-101'))"); i++) await sleep(200); await sleep(500); await a.go(); await a.click("Backup"); await a.click("About and privacy"); await sleep(400); check("reopening once is enough", /Version: money-102$/m.test(await a.text()), await a.text());
  check("no script errors", problems.length === 0, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL", e.message, problems); }
console.log("failures", fails); stop(fails);
