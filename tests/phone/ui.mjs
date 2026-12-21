// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync, readFileSync } from "node:fs";
import { dirname } from "node:path";
const [csv, S] = process.argv.slice(2);
const X = JSON.parse(readFileSync(dirname(csv) + "/expected.json", "utf8")), money = n => n.toFixed(2).replace(".", ",").replace(/\B(?=(\d{3})+,)/g, "."), T0 = X.total;
const has = (text, n) => text.includes(money(Math.round(n * 100) / 100));
const shots = S + "/uishots", dl = S + "/dl", profile = S + "/edge-profile";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
const VERSION = /VERSION = "(.*?)"/.exec(readFileSync(APP + "/sw.js", "utf8"))[1];
let server = spawn(process.execPath, [APP + "/serve.mjs", "8123"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9333", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 75000);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9333/json/version")).json(); } catch {} }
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
    go: async () => { await send("Page.navigate", { url: "http://localhost:8123/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    click: async t => { const ok = await js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'')===${JSON.stringify(t)})??[...document.querySelectorAll('#view button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));b?.click();return !!b})()`); if (!ok) throw new Error("no button " + t); await sleep(250); },
    type: (sel, v) => js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}
try {
  const a = await device(false); await a.go(); await a.shot("1-welcome");
  await a.file("Import AndroMoney CSV", csv);
  check("asked to check the groups after an import", (await a.text()).replaceAll(".", "").includes(`Imported ${X.entries + X.openings} entries Check what counts as a refund`)); await a.click("Categories");
  for (const [k, g] of [["Erstattungen", "refund"], ["Geldanlage", "investment"]]) { await a.type(`select[aria-label="Group of ${k}"]`, g); await sleep(300); }
  await a.click("Accounts");
  let t = await a.text(); check("import shows balances", has(t, T0), t); await a.shot("2-accounts");
  await a.click("Add"); await a.type("#amount", "12,50"); await a.click("Lebensmittel"); await a.shot("3-add");
  check("save button shows amount", /Save 12,50|Save €12\.50/.test(await a.text()));
  check("chip picks usual account", (await a.js("document.querySelector('#f-from').value")) === "Blaue Karte", await a.js("document.querySelector('#f-from').value"));
  await a.js("document.querySelector('#save').click();document.querySelector('#save').click()"); await sleep(400);
  await a.click("Accounts"); t = await a.text(); check("entry counted once", has(t, T0 - 12.5), t);
  await a.click("Add"); await a.click("Save"); check("empty amount refused", /Enter an amount/.test(await a.text()));
  await a.type("#amount", "7"); await a.type("#f-category", "\n"); await a.type("#f-category", "Test <b>x</b>"); await a.click("Save");
  await a.click("History"); check("new category shown as plain text", /Test <b>x<\/b>/.test(await a.text())); await a.shot("4-history");
  await a.js("document.querySelector('#view .row').click()"); await sleep(200); await a.shot("5-edit"); await a.click("Delete entry"); await a.click("Undo");
  await a.click("Accounts"); t = await a.text(); check("delete and undo", has(t, T0 - 19.5), t);
  await a.click("Add"); await a.click("Transfer"); await a.type("#amount", "100"); await a.shot("6-transfer"); await a.click("Save"); await a.click("Accounts");
  check("transfer keeps total", has(await a.text(), T0 - 19.5));
  await a.click("Backup"); await a.type("#password", "short"); await a.type("#password2", "short"); await a.click("Set password"); check("short password refused", /12 characters/.test(await a.text()));
  await a.type("#password", "test-password-123"); await a.type("#password2", "test-password-123"); await a.click("Set password"); await sleep(1200);
  await a.click("Download a copy"); await sleep(1500); t = await a.text(); check("backup recorded", /Everything is saved/.test(t), t); await a.shot("7-backup");
  const files = readdirSync(dl); check("backup file downloaded", files.length === 1 && files[0] === "money.moneyapp", files.join()); renameSync(`${dl}/${files[0]}`, `${dl}/first.moneyapp`); files[0] = "first.moneyapp";
  await a.file("Check or merge", `${dl}/${files[0]}`); t = await a.text(); check("check says identical", /Identical/.test(t), t); await a.shot("8-check");
  check("key cannot be exported", await a.js(`new Promise(r=>{const q=indexedDB.open('money');q.onsuccess=()=>{const g=q.result.transaction('meta').objectStore('meta').get('meta');g.onsuccess=()=>crypto.subtle.exportKey('raw',g.result.key.key).then(()=>r(false),()=>r(true))}})`));
  check("other servers blocked", await a.js("fetch('https://example.com/').then(()=>false,()=>true)"));
  await a.js(`(()=>{const real=matchMedia;window.matchMedia=q=>q.includes('coarse')?{matches:true}:real(q);navigator.canShare=()=>true;navigator.share=async d=>{window.shared=d.files[0].name}})()`);
  await a.click("Close"); await a.click("Save file"); await sleep(600); check("phone share path", (await a.js("window.shared")) === "money.moneyapp" && /File shared/.test(await a.text()));
  await a.js("navigator.share=async()=>{throw new DOMException('x','AbortError')}"); await a.click("Save file"); await sleep(400); check("cancelled share reported", /cancelled/.test(await a.text()));
  server.kill(); await sleep(300); await a.go(); await a.click("Accounts"); check("works with the server off", has(await a.text(), T0 - 19.5));
  server = spawn(process.execPath, [APP + "/serve.mjs", "8123"], { stdio: "ignore" }); await sleep(500);
  const b = await device(true); await b.go(); await b.shot("13-welcome");
  await b.click("About and privacy"); await sleep(400); t = await b.text(); check("about page", /not a bank/.test(t) && /own Google Drive/.test(t) && t.includes("Version: " + VERSION) && (await b.js("document.querySelectorAll('#nav button').length")) === 5, t); await b.shot("14-about"); await b.click("Back"); await b.file("Restore a backup", `${dl}/${files[0]}`);
  await b.type("#open-password", "wrong-password"); await b.click("Open"); await sleep(1000); check("wrong password refused", /Wrong password/.test(await b.text()));
  await b.type("#open-password", "test-password-123"); await b.click("Open"); await sleep(1200); t = await b.text(); check("second device reads it", t.replaceAll(".", "").includes(`${X.entries + X.openings + 3} entries`), t);
  await b.click("Restore this backup"); await sleep(1500); t = await b.text(); check("restored balances match", has(t, T0 - 19.5), t); await b.shot("9-dark-accounts");
  await b.click("Add"); await b.shot("10-dark-add");
  // both devices now add something; b's file is merged into a
  await b.type("#amount", "1"); await b.click("Lebensmittel"); await b.click("Save");
  await a.click("Add"); await a.type("#amount", "2"); await a.click("Lebensmittel"); await a.click("Save");
  await b.click("Backup"); await b.click("Download a copy"); await sleep(1500);
  const newest = readdirSync(dl).find(f => f !== files[0]); check("second backup written", newest === "money.moneyapp", newest);
  await a.click("Backup"); await a.file("Check or merge", `${dl}/${newest}`); t = await a.text(); check("merge preview", /only in this file: 1\. Only in this app: 1\./.test(t), t); await a.shot("11-merge");
  await a.click("Merge into this app"); await sleep(1200); t = await a.text(); check("merge keeps both entries", has(t, T0 - 22.5), t);
  await a.click("Backup"); check("merged entry still to be saved", /Changes not saved to the file: 1/.test(await a.text()), await a.text());
  // one connected file, shared by two tabs' worth of data: simulate "another device" by editing the file directly
  const c = await device(false); await c.go(); await c.file("Restore a backup", `${dl}/${files[0]}`); await c.type("#open-password", "test-password-123"); await c.click("Open"); await sleep(1200); await c.click("Restore this backup"); await sleep(1500);
  await c.js(`(async()=>{const d=await navigator.storage.getDirectory();window.showSaveFilePicker=async()=>d.getFileHandle('money.moneyapp',{create:true});window.showOpenFilePicker=async()=>[await d.getFileHandle('notes.json',{create:true})];
    const w=await(await d.getFileHandle('notes.json',{create:true})).createWritable();await w.write('{"mine":1}');await w.close()})()`);
  const read = () => c.js("(async()=>(await(await(await navigator.storage.getDirectory()).getFileHandle('money.moneyapp')).getFile()).text())()");
  await c.click("Backup"); await c.click("Connect an existing file"); await sleep(500); check("foreign file refused", /not a backup/.test(await c.text()) && (await c.js("(async()=>(await(await(await navigator.storage.getDirectory()).getFileHandle('notes.json')).getFile()).text())()")) === '{"mine":1}');
  await c.click("Create a new file"); await sleep(1200); t = await c.text(); check("file connected", /Sync with money\.moneyapp/.test(t) && /Everything is saved/.test(t), t); await c.shot("12-linked");
  const v1 = await read();
  await c.click("Add"); await c.type("#amount", "3"); await c.click("Lebensmittel"); await c.click("Save"); await sleep(1500);
  const v2 = await read(); check("saved to the file after an entry", v1 !== v2 && JSON.parse(v2).version === 2 && v2.length > 1e4 && v2.length < 1e5, v2.length); // compressed
  await c.click("Backup"); check("nothing left to save", /Everything is saved/.test(await c.text()));
  await c.js(`(async()=>{const core=await import('./core.js');const meta=await new Promise(r=>{const q=indexedDB.open('money');q.onsuccess=()=>{const g=q.result.transaction('meta').objectStore('meta').get('meta');g.onsuccess=()=>r(g.result)}});
    const d=await core.decryptBackup(core.readHeader(await(await meta.file.getFile()).text()),meta.key);d.entries.push({...d.entries.at(-1),id:'other-device',cents:500,modified:new Date().toISOString()});
    const w=await meta.file.createWritable();await w.write(await core.encryptBackup(d,meta.key));await w.close()})()`);
  await c.go(); await sleep(1500); await c.click("Accounts"); t = await c.text(); check("latest file merged on open", has(t, T0 - 27.5), t);
  const v3 = await read(); await c.go(); await sleep(1200); check("no needless rewriting", v3 === await read());
  // reports, compared with the checked yearly figures of the import
  await b.click("Reports"); t = await b.text(); check("month report", /Expenses by category/.test(t) && /12 months/.test(t), t); await b.shot("18-dark-report");
  await c.click("Reports"); await c.shot("19-report"); await c.click("Year"); for (let y = new Date().getFullYear(); y > 2025; y--) { await c.js("document.querySelector('[aria-label=Earlier]').click()"); await sleep(200); } t = await c.text(); const y25 = X.years["2025"];
  check("2025 matches", has(t, y25.income) && has(t, y25.expense) && has(t, y25.invested), t); await c.shot("20-year");
  check("columns add up", await c.js("[...document.querySelectorAll('.columns button')].reduce((s,x)=>s+Number(x.title.split(': ')[1].replace(/[^0-9,−-]/g,'').replace(',','.')),0).toFixed(2)") === y25.expense.toFixed(2));
  await c.click("Essen und Trinken"); check("subcategories open", await c.js("document.querySelectorAll('.bar.inner').length") > 2); await c.js("document.querySelector('.bar.inner').click()"); await sleep(300);
  check("entries behind a bar", /entries/.test(await c.text()) && /^2025 Essen und Trinken/.test(await c.js("document.querySelector('input.search').value")), await c.text()); await c.click("Reports"); check("report keeps its place", /^2025$/m.test(await c.text()));
  await c.js("document.querySelectorAll('.columns button')[2].click()"); await sleep(200); check("tap opens a month", /2025/.test(await c.js("document.querySelector('.stepper b').innerText")) && /last 12 months/.test(await c.text()));
  // correcting a balance, then undoing it
  const bal = n => c.js(`[...document.querySelectorAll('#view button.row')].find(b=>b.innerText.startsWith('${n}')).children[1].innerText.replace(/[^0-9−-]/g,'')`), month = () => c.js("[...document.querySelectorAll('#view .card')][1].innerText");
  await c.click("Accounts"); const was = await bal("Girokonto"), visa = await bal("Blaue Karte"), m0 = await month(); await c.shot("15-accounts");
  await c.click("Girokonto"); await c.type("#real-balance", "abc"); await c.click("Correct balance"); check("bad balance refused", /Enter the balance/.test(await c.text()));
  await c.type("#real-balance", "2.345,67"); check("preview of the correction", /Will be corrected by −/.test(await c.text()), await c.text()); await c.shot("16-correct");
  await c.click("Correct balance"); await sleep(300); check("balance corrected", (await bal("Girokonto")) === "234567" && (await month()) === m0, await c.text()); await c.shot("17-corrected");
  await c.click("Undo"); check("correction undone", (await bal("Girokonto")) === was, await bal("Girokonto"));
  await c.click("Blaue Karte"); check("negative account starts below zero", await c.js("document.querySelector('#below-zero').checked")); await c.type("#real-balance", "100"); await c.click("Correct balance"); await sleep(300);
  check("negative balance", /^[-−]10000$/.test(await bal("Blaue Karte")) && visa !== await bal("Blaue Karte"), await bal("Blaue Karte"));
  check("no script errors", problems.length === 0, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL", e.message, problems); }
console.log("failures", fails); stop(fails);
