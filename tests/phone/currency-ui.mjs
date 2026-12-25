// Accounts in several currencies: a coin and dollars next to euros, transfers with a rate, corrections, undo. Invented data only.
// Args: csv (not used), scratch dir
import { fileURLToPath } from "node:url";
import { actions, SLOW } from "./page.mjs";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync } from "node:fs";
const [csv, S] = process.argv.slice(2);
const shots = S + "/currencyshots", dl = S + "/dl-currency", profile = S + "/edge-currency";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
let server = spawn(process.execPath, [APP + "/serve.mjs", "8161"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9361", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=en-US", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 75000 * SLOW);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9361/json/version")).json(); } catch {} }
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
    go: async () => { await send("Page.navigate", { url: "http://localhost:8161/" }, s); await sleep(900); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
    shot: async n => writeFileSync(`${shots}/${n}.png`, Buffer.from((await send("Page.captureScreenshot", {}, s)).data, "base64")),
    text: () => js("document.body.innerText"),
    ...actions(js),
    file: async (label, path) => { let result; for (let i = 0; i < 80 && result?.subtype !== "node"; i++) { if (i) await sleep(100); ({ result } = await send("Runtime.evaluate", { expression: `[...document.querySelectorAll('button')].find(b=>b.innerText.startsWith(${JSON.stringify(label)}))?.previousSibling` }, s)); } if (result?.subtype !== "node") throw new Error("no file button " + label + ": " + await js("document.body.innerText")); const before = await js("document.querySelector('#view').innerText"); await send("DOM.setFileInputFiles", { files: [path.replaceAll("/", "\\")], objectId: result.objectId }, s); await sleep(1500); for (let i = 0; i < 80 && await js("document.querySelector('#view').innerText") === before; i++) await sleep(100); } };
}

const row = (d, name) => d.js(`[...document.querySelectorAll('#view .total, #view .row')].find(r => r.innerText.startsWith(${JSON.stringify(name)}))?.innerText.replace(/\\s+/g, ' ')`);
/** Saving is over once nothing holds the lock of the data. */
const settle = async d => { do await sleep(150); while (await d.js("navigator.locks.query().then(q => q.held.length + q.pending.length)")); await sleep(100); };
const balance = async (d, name) => { await d.click("Accounts"); return row(d, name); };
const value = (d, id) => d.js(`document.querySelector(${JSON.stringify(id)})?.value`);
const pick = async (d, id, v) => { await d.type(id, v); await sleep(200); };
const addAccount = async (d, name, code, start, rate, more = async () => {}) => {
  await d.click("Accounts"); await d.type("#account-name", name); await pick(d, "#account-currency", code); await more(); await d.type("#account-start", start); if (rate) await d.type("#f-rate", rate); await d.click("Add account"); await settle(d);
};
const near = (x, y) => Math.abs(Number(String(x).replaceAll(",", "")) - y) < 1e-6;
let last;
try {
  const a = last = await device(false); await a.go();
  await a.type("#currency", "EUR"); await a.type("#account-name", "Giro"); await a.type("#account-start", "10000"); await a.click("Start"); await a.js("new Promise(r => { const wait = () => document.querySelector('#f-category') ? r() : setTimeout(wait, 50); wait(); })");
  check("no rates without other currencies", !/Exchange rates/.test((await a.click("Accounts"), await a.text())));
  await addAccount(a, "Dollars", "USD", "0"); check("a rate is needed", /Enter the exchange rate/.test(await a.text()));
  check("dollars are quoted per euro", /1 EUR =\s*USD/.test(await a.js("document.querySelector('.rate').innerText")));
  await a.type("#f-rate", "1.25"); await a.click("Add account"); await settle(a);
  await addAccount(a, "Wallet", "BTC", "0.5", "80000"); check("a coin with its value", await balance(a, "Wallet") === "Wallet 0.5 BTC €40,000.00 ›", await balance(a, "Wallet"));
  await addAccount(a, "Vault", "\n", "2", "", async () => { await a.type("#account-code", "x"); }); check("the code is checked", /Enter a short code/.test(await a.text()));
  await a.type("#account-code", "xgo"); await a.type("#account-code-name", "Gold coins"); await a.type("#f-rate", "3000"); await a.click("Add account"); await settle(a);
  check("own currency", await balance(a, "Vault") === "Vault 2 XGO €6,000.00 ›", await balance(a, "Vault")); check("total in euros", await row(a, "Total") === "Total €56,000.00", await row(a, "Total"));
  await a.js("document.querySelector('#toast').className=''"); await a.shot("accounts"); check("its name is shown", /XGO – Gold coins/.test(await a.text()));

  const transfer = async (amount, from, to) => { await a.click("Add"); await a.click("Transfer"); await a.type("#amount", amount); await pick(a, "#f-from", from); await pick(a, "#f-to", to); await pick(a, "#f-category", "Transfer"); };
  await transfer("1000", "Giro", "Dollars"); check("received amount from the last rate", near(await value(a, "#f-got"), 1250), await value(a, "#f-got"));
  await a.type("#f-rate", "1.2"); check("a new rate changes it", near(await value(a, "#f-got"), 1200), await value(a, "#f-got")); await a.shot("transfer");
  await a.type("#f-got", "1190"); check("or the amount gives the rate", near(await value(a, "#f-rate"), 1.19), await value(a, "#f-rate")); await a.click("Save"); await settle(a);
  check("both balances", await balance(a, "Dollars") === "Dollars $1,190.00 €1,000.00 ›" && /9,000\.00/.test(await row(a, "Giro")), [await row(a, "Dollars"), await row(a, "Giro")].join());
  await transfer("595", "Dollars", "Wallet"); await a.type("#f-got", "0.005"); check("between two others", /Counts as €500\.00/.test(await a.js("document.querySelector('#f-worth').innerText")), await a.js("document.querySelector('#f-worth').innerText")); await a.click("Save"); await settle(a);
  check("the coin follows its new rate", await balance(a, "Wallet") === "Wallet 0.505 BTC €50,500.00 ›", await balance(a, "Wallet"));

  await a.click("Add"); await a.click("Expense"); await a.type("#amount", "119"); await pick(a, "#f-category", "Groceries"); await pick(a, "#f-from", "Dollars"); check("an expense is valued", /Counts as €100\.00.*Your rate of/.test(await a.js("document.querySelector('#f-worth').innerText")), await a.text());
  await a.js("document.querySelector('#f-swap').click()"); await sleep(200); check("the rate can be turned round", /1 USD =/.test(await a.js("document.querySelector('.rate').innerText"))); await a.click("Save"); await settle(a);
  await a.click("Reports"); check("reports are in euros", /Expenses, refunds deducted\s*€100\.00/.test(await a.text()), await a.text());
  await a.click("Accounts"); await a.click("USD"); await a.type("#f-rate", "2"); await a.click("Save"); await settle(a);
  check("a new rate values the balance", await balance(a, "Dollars") === "Dollars $476.00 €238.00 ›", await balance(a, "Dollars")); await a.click("Reports"); check("but not past expenses", /Expenses, refunds deducted\s*€100\.00/.test(await a.text()));
  await a.click("History"); const t = await a.text(); check("history shows both", /\$119\.00/.test(t) && /€100\.00/.test(t) && /→ 0\.005 BTC/.test(t), t); await a.shot("history");
  await a.click("Groceries"); await a.type("#f-note", "Lunch"); await a.click("Save"); await settle(a); await a.click("Reports"); check("changing a note keeps the value", /Expenses, refunds deducted\s*€100\.00/.test(await a.text()), await a.text());

  await a.click("Accounts"); await a.click("Wallet"); await a.type("#real-balance", "0.51"); check("correction in the coin", /\+0\.005 BTC/.test(await a.text()), await a.text()); await a.click("Correct balance"); await settle(a); check("corrected", /0\.51 BTC/.test(await balance(a, "Wallet")), await row(a, "Wallet"));
  await a.click("Add"); await a.click("Expense"); await a.type("#amount", "10"); await pick(a, "#f-from", "Dollars"); await pick(a, "#f-category", "Groceries"); await a.type("#f-rate", "4"); await a.js("document.querySelector('#save').click()"); await settle(a); await a.js("document.querySelector('#toast button').click()"); await settle(a);
  check("undo also takes the rate back", await balance(a, "Dollars") === "Dollars $476.00 €238.00 ›", await balance(a, "Dollars"));

  const before = await balance(a, "Total");
  await a.go(); check("everything is still there after a restart", await balance(a, "Total") === before && /0\.51 BTC/.test(await row(a, "Wallet")), await a.text());
  check("no errors in the page", !problems.length, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL stopped:", e.stack, "\n" + await last?.text().catch(() => ""), problems.join("\n")); await last?.shot("stopped"); }
console.log(fails ? `${fails} failed` : "all passed");
stop(fails ? 1 : 0);
