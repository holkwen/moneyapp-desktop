// Someone new without any data: first account, currency, starter categories, refunds, a second device. Invented data only;
// its pictures (start-*.png) are also the ones in the guide. Args: csv (not used), scratch dir
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
const [csv, S] = process.argv.slice(2);
const shots = S + "/startshots", dl = S + "/dl-start", profile = S + "/edge-start";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
let server = spawn(process.execPath, [APP + "/serve.mjs", "8148"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9348", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=en-US", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 75000);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9348/json/version")).json(); } catch {} }
const ws = new WebSocket(ver.webSocketDebuggerUrl); await new Promise(r => ws.onopen = r);
let id = 0; const wait = new Map(), problems = [];
ws.onmessage = m => { const d = JSON.parse(m.data);
  if (d.id) { const [a, b] = wait.get(d.id); wait.delete(d.id); d.error ? b(new Error(JSON.stringify(d.error))) : a(d.result); }
  else if (d.method === "Runtime.exceptionThrown") problems.push(d.params.exceptionDetails.exception?.description ?? d.params.exceptionDetails.text);
  else if (d.method === "Page.javascriptDialogOpening") { dialogs.push(d.params.message); send("Page.handleJavaScriptDialog", { accept: true }, d.sessionId); } };
const dialogs = [];
const send = (method, params = {}, sessionId) => new Promise((a, b) => { wait.set(++id, [a, b]); ws.send(JSON.stringify({ id, method, params, sessionId })); });

async function device(dark, iphone = false, language = "en-US") {
  const { browserContextId } = await send("Target.createBrowserContext");
  await send("Browser.setDownloadBehavior", { behavior: "allow", downloadPath: dl.replaceAll("/", "\\"), browserContextId });
  const { targetId } = await send("Target.createTarget", { url: "about:blank", browserContextId });
  const { sessionId: s } = await send("Target.attachToTarget", { targetId, flatten: true });
  for (const d of ["Page", "Runtime", "DOM", "Network"]) await send(d + ".enable", {}, s);
  await send("Emulation.setDeviceMetricsOverride", { width: 390, height: 800, deviceScaleFactor: 1, mobile: false }, s);
  await send("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: dark ? "dark" : "light" }] }, s);
  await send("Emulation.setLocaleOverride", { locale: "en-US" }, s); await send("Emulation.setUserAgentOverride", { userAgent: "test", acceptLanguage: language }, s);
  if (iphone) await send("Page.addScriptToEvaluateOnNewDocument", { source: "Object.defineProperty(navigator,'standalone',{value:false})" }, s);
  const js = async e => { const r = await send("Runtime.evaluate", { expression: e, awaitPromise: true, returnByValue: true, userGesture: true }, s); if (r.exceptionDetails) throw new Error(e + " -> " + (r.exceptionDetails.exception?.description ?? r.exceptionDetails.text)); return r.result.value; };
  return { s, js,
    go: async () => { await send("Page.navigate", { url: "http://localhost:8148/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    click: async t => { const ok = await js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'')===${JSON.stringify(t)})??[...document.querySelectorAll('#view button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));b?.click();return !!b})()`); if (!ok) throw new Error("no button " + t); await sleep(250); },
    type: (sel, v) => js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}

const at = days => { const d = new Date(Date.now() - days * 864e5); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; };
const enter = async (d, type, amount, category, date, note = "") => {
  await d.click("Add"); await d.click(type); await d.type("#amount", amount); if (category) await d.type("#f-category", category); await d.type("#f-date", date); if (note) await d.type("#f-note", note); await d.click("Save");
};
const row = (d, name) => d.js(`[...document.querySelectorAll('#view .row')].find(r => r.innerText.startsWith(${JSON.stringify(name)}))?.innerText.replace(/\\s+/g, ' ')`);
try {
  const p = await device(false, true); await p.go(); check("iPhone: home screen first", /First add this page to your home screen/.test(await p.text())); await p.shot("start-iphone");
  const a = await device(false); await a.go(); let t = await a.text();
  check("no iPhone hint elsewhere", !/home screen/.test(t)); check("currency proposed from the language", await a.js("document.querySelector('#currency').value") === "USD");
  check("starting is the main button", await a.js("[...document.querySelectorAll('#view button.primary')].map(b => b.innerText).join()") === "Start");
  await a.click("Accounts"); check("accounts page leads to the start, too", /Start with your first account/.test(await a.text())); await a.click("Add");
  await a.click("Start"); check("a name is needed", /Enter a name/.test(await a.text())); await a.type("#account-name", "Checking"); await a.type("#account-start", "abc"); await a.click("Start"); check("a clear balance is needed", /Enter the balance/.test(await a.text()));
  await a.type("#account-start", "1500"); await a.js("document.querySelector('#toast').className=''"); await a.shot("start-1-welcome"); await a.click("Start"); for (let i = 0; i < 40 && !(await a.js("!!document.querySelector('#f-category')")); i++) await sleep(150); t = await a.text();
  check("ready to enter", /New entry/.test(t) && await a.js("document.querySelector('#f-from').value") === "Checking");
  const offered = await a.js("[...document.querySelector('#f-category').options].map(o => o.value)"); check("starter categories", offered.includes("Groceries") && !offered.includes("Salary") && !offered.includes("Refunds"), offered.join());
  await a.click("Accounts"); await a.type("#account-name", "Cash"); await a.type("#account-start", "80"); await a.click("Add account"); check("starts in dollars", /\$1,580\.00/.test(await a.text()), await a.text());
  const month = new Date().getDate();
  for (const [i, x] of [95, 64, 33].entries()) { await enter(a, "Income", "2400", "Salary", at(x)); await enter(a, "Expense", String(820), "Housing", at(x)); await enter(a, "Expense", String(310 + i * 35), "Groceries", at(x)); await enter(a, "Expense", String(90 - i * 12), "Leisure", at(x)); }
  await enter(a, "Expense", "820", "Housing", at(0)); await enter(a, "Expense", "64,30", "Groceries", at(0)); await enter(a, "Expense", "38,50", "Eating out", at(0), "Pizza with friends"); await enter(a, "Expense", "49", "Clothing", at(0), "Shoes");
  await enter(a, "Income", "49", "Refunds", at(0), "Shoes returned"); await enter(a, "Transfer", "50", "", at(0)).catch(() => {});
  await a.click("Accounts"); const spent = await row(a, "Expenses"), income = await row(a, "Income"); check("a refund lowers the expenses", spent.includes("$922.80") && income.includes("$0.00"), `${spent} | ${income}`);
  // a new category that is a refund, set on the phone
  await a.click("Add"); await a.click("Income"); await a.type("#amount", "10"); await a.type("#f-category", "\n"); await a.type("#f-category", "Cashback"); await a.click("Save"); await a.click("Accounts"); check("not set: income", (await row(a, "Income")).includes("$10.00"));
  await a.click("Backup"); await a.click("Categories"); await a.js("(()=>{const s=document.querySelector('select[aria-label=\"Group of Cashback\"]');s.value='refund';s.dispatchEvent(new Event('change',{bubbles:true}))})()"); await sleep(300);
  await a.js("document.querySelector('button[aria-label=\"Hide Children\"]').click()"); await sleep(300); check("hidden", await a.js("document.querySelector('button[aria-label=\"Show Children\"]') !== null")); await a.js("document.querySelector('#toast').className=''"); await a.shot("start-4-categories");
  await a.click("Accounts"); check("group set on the phone", (await row(a, "Income")).includes("$0.00") && (await row(a, "Expenses")).includes("$912.80")); await a.click("Add"); check("hidden category not offered", !(await a.js("[...document.querySelector('#f-category').options].map(o => o.value)")).includes("Children"));
  await a.type("#amount", "12,50"); await a.type("#f-category", "Groceries"); await a.type("#f-note", "Market"); await a.js("document.querySelector('#toast').className=''"); await a.shot("start-2-add"); await a.click("Reports"); await a.js("document.querySelector('button[aria-label=Earlier]').click()"); await sleep(200); await a.shot("start-3-reports");
  // the file on a second device with another currency by default
  await a.click("Backup"); await a.type("#password", "test-password-123"); await a.type("#password2", "test-password-123"); await a.click("Set password"); await sleep(900); await a.click("Download a copy"); let f; for (let i = 0; i < 40 && !f; i++) { await sleep(100); f = readdirSync(dl).find(x => x.endsWith(".moneyapp")); }
  const b = await device(true, false, "en-CA"); /* would propose another currency */ await b.go(); await b.shot("start-dark"); await b.file("Restore a backup", `${dl}/${f}`); await b.type("#open-password", "test-password-123"); await b.click("Open"); await sleep(900); t = await b.text(); check("preview in the file's currency", /total balance \$/.test(t) && !/CA\$/.test(t), t);
  await b.click("Restore this backup"); await sleep(500); check("second device has the same", (await row(b, "Expenses")).includes("$912.80") && (await row(b, "Total")) === (await (await a.click("Accounts"), row(a, "Total")))); await b.click("Backup"); await b.click("Categories"); check("categories arrived", await b.js("document.querySelector('select[aria-label=\"Group of Cashback\"]').value") === "refund"); await b.shot("start-dark-categories");
  check("no errors in the page", problems.length === 0, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL", e.message); }
console.log(`failures ${fails}`); stop(fails ? 1 : 0);
