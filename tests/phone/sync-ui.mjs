// Drives the app in headless Edge with a throwaway profile. Args: csv, scratch dir
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import https from "node:https";
import vm from "node:vm";
import { createHash } from "node:crypto";
import { readFileSync, mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
import { dirname } from "node:path";
const [csv, S] = process.argv.slice(2);
const X = JSON.parse(readFileSync(dirname(csv) + "/expected.json", "utf8")), money = n => n.toFixed(2).replace(".", ",").replace(/\B(?=(\d{3})+,)/g, "."), T0 = X.total;
const cents = change => String(Math.round((T0 + change) * 100));
const shots = S + "/syncshots", dl = S + "/dl2", profile = S + "/edge-profile2";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
let server = spawn(process.execPath, [APP + "/serve.mjs", "8124"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9334", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--ignore-certificate-errors", "--host-resolver-rules=MAP script.google.com 127.0.0.1:8443,MAP script.googleusercontent.com 127.0.0.1:8443", "--lang=de-DE", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, Number(process.env.DBG ?? 110000));
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9334/json/version")).json(); } catch {} }
const ws = new WebSocket(ver.webSocketDebuggerUrl); await new Promise(r => ws.onopen = r);
let id = 0; const wait = new Map(), problems = [];
ws.onmessage = m => { const d = JSON.parse(m.data);
  if (d.id) { const [a, b] = wait.get(d.id); wait.delete(d.id); d.error ? b(new Error(JSON.stringify(d.error))) : a(d.result); }
  else if (d.method === "Runtime.exceptionThrown") problems.push(d.params.exceptionDetails.exception?.description ?? d.params.exceptionDetails.text);
  else if (d.method === "Page.javascriptDialogOpening") { dialogs.push(d.params.message); send("Page.handleJavaScriptDialog", { accept: true }, d.sessionId); } };
const dialogs = [];
const send = (method, params = {}, sessionId) => (process.env.DBG && console.log(">", method, JSON.stringify(params).slice(0,110))) || new Promise((a, b) => { wait.set(++id, [a, b]); ws.send(JSON.stringify({ id, method, params, sessionId })); });

async function device(dark) {
  const { browserContextId } = await send("Target.createBrowserContext");
  await send("Browser.setDownloadBehavior", { behavior: "allow", downloadPath: dl.replaceAll("/", "\\"), browserContextId });
  const { targetId } = await send("Target.createTarget", { url: "about:blank", browserContextId });
  const { sessionId: s } = await send("Target.attachToTarget", { targetId, flatten: true });
  for (const d of ["Page", "Runtime", "DOM"]) await send(d + ".enable", {}, s);
  await send("Emulation.setDeviceMetricsOverride", { width: 390, height: 800, deviceScaleFactor: 1, mobile: false }, s);
  await send("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: dark ? "dark" : "light" }] }, s);
  await send("Page.addScriptToEvaluateOnNewDocument", { source: "Object.defineProperty(navigator,'language',{value:'en-US'})" }, s);
  const js = async e => { const r = await send("Runtime.evaluate", { expression: e, awaitPromise: true, returnByValue: true, userGesture: true }, s); if (r.exceptionDetails) throw new Error(e + " -> " + (r.exceptionDetails.exception?.description ?? r.exceptionDetails.text)); return r.result.value; };
  return { s, js,
    go: async () => { await send("Page.navigate", { url: "http://localhost:8124/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    click: async t => { const ok = await js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'')===${JSON.stringify(t)})??[...document.querySelectorAll('#view button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));b?.click();return !!b})()`); if (!ok) throw new Error("no button " + t); await sleep(250); },
    type: (sel, v) => js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}

let drive = [], online = true, delay = 0, writes = 0, answers = new Map(), beforeWrite = null;
const file = (name, text) => ({ name, text, at: Date.now(), getBlob() { return { getDataAsString: () => this.text }; }, getLastUpdated() { return this.at; }, setContent(t) { this.text = t; this.at = Date.now(); writes++; return this; } });
const KEY = "k".repeat(20) + "Z9"; let property = null;
const ctx = vm.createContext({ PropertiesService: { getScriptProperties: () => ({ getProperty: n => n === "ACCESS_KEY" ? property : null }) }, LockService: { getScriptLock: () => ({ held: false, waitLock() { this.held = true; }, hasLock() { return this.held; }, releaseLock() { this.held = false; } }) },
  ContentService: { MimeType: { JSON: 1 }, createTextOutput: t => ({ t, setMimeType() { return this; } }) },
  DriveApp: { searchFiles: () => { const l = [...drive]; return { hasNext: () => l.length > 0, next: () => l.shift() }; }, createFile: (n, t) => { const f = file(n, t); writes++; drive.push(f); return f; } },
  Utilities: { DigestAlgorithm: {}, Charset: {}, computeDigest: (a, t) => createHash("sha256").update(t).digest(), base64Encode: b => b.toString("base64") } });
vm.runInContext(readFileSync(APP + "/sync/Code.gs", "utf8"), ctx);
// like Google: a redirect to a second address that holds the answer; no answer to preflight requests
https.createServer({ key: readFileSync(S + "/k.pem"), cert: readFileSync(S + "/c.pem") }, async (req, res) => {
  if (!online) return req.socket.destroy();
  const cors = { "Access-Control-Allow-Origin": "*" };
  if (req.method === "POST" && req.headers.host === "script.google.com") {
    let body = ""; for await (const c of req.setEncoding("utf8")) body += c;
    await sleep(delay);
    const key = String(answers.size); answers.set(key, ctx.doPost({ postData: { contents: body } }).t);
    res.writeHead(302, { ...cors, Location: "https://script.googleusercontent.com/macros/echo?k=" + key }).end();
  } else if (req.method === "GET" && req.headers.host === "script.googleusercontent.com") res.writeHead(200, { ...cors, "Content-Type": "application/json" }).end(answers.get(new URL(req.url, "https://x").searchParams.get("k")));
  else res.writeHead(405).end();
}).listen(8443, "127.0.0.1");
const core = await import("file:///" + APP + "/core.js");
const total = async (d, value) => { await d.click("Accounts"); const t = await d.text(); return t.replace(/[.,]/g, "").includes(value); };
const until = async f => { for (let i = 0; i < 40; i++) { if (await f()) return true; await sleep(150); } return false; };
const add = async (d, amount) => { await d.click("Add"); await d.type("#amount", amount); await d.click("Lebensmittel"); await d.click("Save"); };
const saved = async d => { await d.click("Backup"); return /Everything is saved/.test(await d.text()); };
const PASSWORD = "test-password-123", ADDRESS = "https://script.google.com/macros/s/AKfy_test-1/exec";
const connect = async (d, key = KEY) => { await d.click("Backup"); await d.js("document.querySelector('#sync-address').closest('details').open=true"); await d.type("#sync-address", ADDRESS); await d.type("#sync-key", key); await d.click("Connect"); await sleep(1500); };
try {
  const a = await device(false); await a.go(); await a.file("Import AndroMoney CSV", csv);
  await a.click("Backup"); await a.type("#password", PASSWORD); await a.type("#password2", PASSWORD); await a.click("Set password"); await sleep(1000);
  await a.js("document.querySelector('#sync-address').closest('details').open=true"); await a.type("#sync-address", "https://evil.example/exec"); await a.click("Connect"); check("other addresses refused", /not a script address/.test(await a.text()));
  await connect(a); check("refused while the script has no key", /ACCESS_KEY is not set/.test(await a.text()) && !drive.length); property = KEY;
  await connect(a, "wrong-key-wrong-key-wrong"); check("wrong key refused", /access key is missing or wrong/.test(await a.text()) && !drive.length);
  await connect(a, "short"); check("missing key noticed in the app", /Enter the access key/.test(await a.text()));
  await connect(a); let t = await a.text(); check("connected and uploaded", drive.length === 1 && /Automatic sync with Google Drive is on/.test(t) && /Everything is saved/.test(t), t); await a.shot("1-connected");
  check("Drive only sees encrypted data", !/Rote Karte|entries/.test(drive[0].text));
  writeFileSync(dl + "/copy.moneyapp", drive[0].text);
  const b = await device(true); await b.go(); await b.file("Restore a backup", dl + "/copy.moneyapp"); await b.type("#open-password", PASSWORD); await b.click("Open"); await sleep(1200); await b.click("Restore this backup"); await sleep(1200);
  let w = writes; await connect(b); check("second device connects without rewriting", writes === w && await saved(b));
  await add(a, "10"); check("entry sent by itself", await until(() => saved(a)) && writes === w + 1);
  await b.go(); check("other device gets it on opening", await until(() => total(b, cents(-10))), await b.text());
  // both add while neither has seen the other's entry
  delay = 400; await Promise.all([add(a, "1"), add(b, "2")]); await sleep(3500); delay = 0;
  check("both saved", await until(() => saved(a)) && await until(() => saved(b)));
  await a.go(); await b.go(); check("simultaneous entries both kept", await until(() => total(a, cents(-13))) && await until(() => total(b, cents(-13))), await a.text());
  // saving does not wait for a slow network, and an entry made during a sync is not lost
  delay = 1500; await add(a, "3"); await sleep(1800); const t0 = Date.now(); await add(a, "4"); check("saving does not wait for the network", Date.now() - t0 < 1500 && /Saved 4/.test(await a.text())); await sleep(1500); delay = 0;
  check("entry made during a sync is sent", await until(() => saved(a)));
  online = false; await add(a, "5"); await sleep(2200); await a.click("Backup"); t = await a.text(); check("offline is explained", /could not be reached/.test(t) && /Changes not saved to the file: 1/.test(t), t); await a.shot("2-offline");
  online = true; await a.go(); check("sent on next opening", await until(() => saved(a)));
  await b.click("Add"); await b.type("#amount", "77"); await b.js("window.dispatchEvent(new Event('online'))"); await sleep(1500); check("half-typed entry is left alone", (await b.js("document.querySelector('#amount').value")) === "77");
  check("and the changes still arrived", await total(b, cents(-25)), await b.text());
  // someone overwrites the file
  const good = drive[0].text; drive[0].text = JSON.stringify({ ...JSON.parse(good), data: JSON.parse(good).data.replace(/^..../, "AAAA") }); w = writes; await add(a, "6"); await sleep(2500);
  await a.click("Backup"); check("damaged file is reported, not overwritten or merged", writes === w && /damaged/.test(await a.text())); drive[0].text = good; await a.click("Sync now"); await sleep(1500); check("recovers when the file is good again", await saved(a));
  drive.push(file("money.moneyapp", good)); drive.sort((x, y) => y.at - x.at); await a.click("Sync now"); await sleep(1200); check("duplicate files are mentioned", /2 files named/.test(await a.text())); drive = [drive[0]];
  const final = await core.decryptBackup(core.readHeader(drive[0].text), await core.deriveKey(PASSWORD, JSON.parse(drive[0].text).salt)); check("final file is complete", final.entries.length === X.entries + X.openings + 7, final.entries.length);
  check("script refuses other content", /not a Money file/.test(ctx.doPost({ postData: { contents: JSON.stringify({ key: KEY, base: createHash("sha256").update(drive[0].text).digest("base64"), text: "{}" }) } }).t));
  const ask = r => ctx.doPost({ postData: { contents: JSON.stringify(r) } }).t;
  check("address alone gives nothing", [{ base: "unknown" }, { base: "unknown", key: "" }, { base: "unknown", key: null }, { base: "unknown", key: [KEY] }].every(r => { const x = JSON.parse(ask(r)); return x.error && x.text === undefined && x.hash === undefined; }));
  property = "new-key-new-key-new-key"; w = writes; await a.click("Backup"); await a.click("Sync now"); await sleep(800); check("changing the key locks devices out", writes === w && /access key is missing or wrong/.test(await a.text()));
  await a.click("Backup"); await a.js("[...document.querySelectorAll('details')].forEach(d=>d.open=true)"); await a.click("Turn off on this device"); await sleep(300); w = writes; await add(a, "8"); await sleep(2200); check("nothing is sent once turned off", writes === w);
  // a forgotten password, as the guide describes it
  const sumOf = d => d.js("[...document.querySelectorAll('#view .row')].find(r => r.innerText.startsWith('Total')).innerText"), message = async (d, re) => until(async () => re.test(await d.text()));
  const renew = async (d, p) => { await d.click("Backup"); await d.js("[...document.querySelectorAll('details')].forEach(d=>d.open=true)"); await d.type("#password", p); await d.type("#password2", p); await d.click("Set password"); await message(d, /Password set/); };
  const adopt = async (d, p, button) => { writeFileSync(dl + "/new.moneyapp", drive[0].text); await d.click("Backup"); await d.file("Check or merge", dl + "/new.moneyapp"); await until(() => d.js("!!document.querySelector('#open-password')")); await d.type("#open-password", p); await d.click("Open"); const ok = await until(() => d.js(`[...document.querySelectorAll('#view button')].some(b => b.innerText === ${JSON.stringify(button)})`)); if (ok) await d.click(button); await sleep(300); return ok; };
  property = KEY; await connect(a); await until(() => saved(a)); await b.click("Backup"); await b.click("Sync now"); await until(() => saved(b)); w = writes;
  await renew(a, "another-password-456"); await a.click("Sync now"); check("new password: a device in sync replaces the file", await until(() => saved(a)) && writes === w + 1 && drive.length === 1);
  check("same entries: the other device can take over the password", await adopt(b, "another-password-456", "Use this file's password")); await b.click("Backup"); await b.click("Sync now"); await sleep(600); check("and syncs again", await saved(b) && !/another password/.test(await b.text()), await b.text());
  await renew(a, "third-password-789"); await add(b, "9"); await until(() => saved(b)); w = writes; await a.click("Backup"); await a.click("Sync now"); check("another device saved in between: nothing is overwritten", await message(a, /saved with another password/) && writes === w);
  drive.length = 0; await a.click("Backup"); await a.click("Sync now"); check("new file after deleting the old one", await until(async () => drive.length === 1 && await saved(a)));
  check("the other device merges", await adopt(b, "third-password-789", "Merge into this app")); await b.click("Backup"); await b.click("Sync now"); await until(() => saved(b)); await a.click("Backup"); await a.click("Sync now"); await sleep(600); await b.click("Accounts"); await a.click("Accounts"); check("both have the same total", await sumOf(a) === await sumOf(b), `${await sumOf(a)} ${await sumOf(b)}`);
  check("no script errors", problems.length === 0, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL", e.message, problems); }
console.log("failures", fails); stop(fails);
