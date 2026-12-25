// Recurring payments: entering, months passing, confirming, skipping, changing, pausing, and the same file on a second device. Invented data only.
// Args: csv (not used), scratch dir
import { fileURLToPath } from "node:url";
import { actions, SLOW } from "./page.mjs";
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync, readdirSync, rmSync, renameSync, copyFileSync } from "node:fs";
const [csv, S] = process.argv.slice(2);
const shots = S + "/recurshots", dl = S + "/dl-recur", profile = S + "/edge-recur";
for (const d of [dl, profile]) rmSync(d, { recursive: true, force: true });
for (const d of [shots, dl]) mkdirSync(d, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
let server = spawn(process.execPath, [APP + "/serve.mjs", "8163"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9363", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=en-US", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 130000 * SLOW);
let fails = 0;
const check = (n, ok, info = "") => { if (!ok) fails++; console.log(ok ? "ok  " : "FAIL", n, ok ? "" : info); };
let ver; for (let i = 0; i < 50 && !ver; i++) { await sleep(200); try { ver = await (await fetch("http://127.0.0.1:9363/json/version")).json(); } catch {} }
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
    go: async () => { await send("Page.navigate", { url: "http://localhost:8163/" }, s); await sleep(250); for (let i = 0; i < 80 && !await js("!!document.querySelector('#nav button')").catch(() => false); i++) await sleep(100); },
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

/** Opens the app as if it were noon on that day. */
const on = async (d, day) => {
  if (d.clock) await send("Page.removeScriptToEvaluateOnNewDocument", { identifier: d.clock }, d.s);
  d.clock = (await send("Page.addScriptToEvaluateOnNewDocument", { source: `{ const Real = Date, start = new Real("${day}T12:00").getTime(), real = Real.now(); const now = () => start + Real.now() - real;
    globalThis.Date = class extends Real { constructor(...a) { if (a.length) super(...a); else super(now()); } static now() { return now(); } }; }` }, d.s)).identifier;
  await d.go(); await settle(d); await sleep(200);
};
const money = async (d, name = "Giro") => (await balance(d, name))?.match(/-?€[\d,.]+/g)?.at(-1);
const hint = d => d.js("document.querySelector('#f-next')?.innerText");
const toast = d => d.js("document.querySelector('#toast').innerText");
const list = async d => { await d.click("Accounts"); await d.click("Recurring payments"); return (await d.text()).replace(/\s+/g, " "); };
let last;
try {
  const a = last = await device(false); await on(a, "2026-09-02");
  await a.type("#currency", "EUR"); await a.type("#account-name", "Giro"); await a.type("#account-start", "10000"); await a.click("Start"); await settle(a); await sleep(300);
  await a.click("Accounts"); await a.type("#account-name", "Savings"); await a.click("Add account"); await settle(a);
  check("empty list explains itself", /There are none yet/.test(await list(a)));

  // rent since July: the entry typed, and the two payments missed since
  await a.click("New recurring payment"); check("starts with a schedule", await value(a, "#f-repeat") === "month");
  await a.type("#amount", "900"); await pick(a, "#f-category", "Housing"); await a.type("#f-date", "2026-07-01"); await a.type("#f-every", "0"); await a.click("Save"); check("interval is checked", /from 1 to 99/.test(await toast(a)), await toast(a));
  await a.type("#f-every", "1"); await a.type("#f-end", "2026-06-01"); await a.click("Save"); check("end is checked", /before the first/.test(await toast(a))); await a.type("#f-end", "");
  await a.type("#f-date", "2024-07-01"); await a.click("Save"); check("no years of past payments", /at most a year/.test(await toast(a))); await a.type("#f-date", "2026-07-01");
  check("shows what follows", /Every month\..*Thu, Oct 1, 2026; Mon, Nov 2, 2026.*added now: 2/.test(await hint(a)), await hint(a));
  await a.js("document.querySelector('#toast').className=''; document.querySelector('#f-next').scrollIntoView({block:'end'})"); await a.shot("recur-form"); await a.click("Save"); await settle(a);
  check("three rents", await money(a) === "€7,300.00", await money(a)); await a.click("History"); check("on working days", /Mon, Aug 3, 2026/.test(await a.text()) && /Tue, Sep 1, 2026/.test(await a.text()), await a.text());

  // salary on the last working day: no entry yet
  await a.click("Add"); await a.click("Income"); await a.type("#amount", "3000"); await pick(a, "#f-category", "Salary"); await pick(a, "#f-repeat", "last"); check("no choice of days for the last one", await a.js("!document.querySelector('#f-shift')"));
  check("last working day", /last working day.*Wed, Sep 30, 2026; Fri, Oct 30, 2026/.test(await hint(a)), await hint(a)); await a.click("Save"); await settle(a); check("not booked early", await money(a) === "€7,300.00", await money(a));
  // electricity, amount varies
  await a.click("Add"); await a.click("Expense"); await a.type("#amount", "80"); await pick(a, "#f-category", "Utilities"); await a.type("#f-date", "2026-08-10"); await pick(a, "#f-repeat", "month"); await a.js("document.querySelector('#f-ask').click()"); await a.click("Save"); await settle(a);
  // savings every week from tomorrow, and undo
  const weekly = async () => { await a.click("Add"); await a.click("Transfer"); await a.type("#amount", "50"); await pick(a, "#f-category", "Transfer"); await pick(a, "#f-from", "Giro"); await pick(a, "#f-to", "Savings"); await a.type("#f-date", "2026-09-03"); await pick(a, "#f-repeat", "week"); check("days off for transfers", await value(a, "#f-shift") === "next"); await a.click("Save"); await settle(a); };
  await weekly(); check("nothing in advance", await money(a) === "€7,220.00", await money(a));
  await a.click("Undo"); await settle(a); check("undone", !/Savings/.test(await list(a)), await list(a)); await weekly();
  let t = await list(a); check("list and what comes", /Next 31 days/.test(t) && /Housing Every month · Next: Thu, Oct 1, 2026/.test(t) && !/To confirm/.test(t), t); await a.js("document.querySelector('#toast').className=''"); await a.shot("recur-list");

  // Giro has 7220; until 3 October rent, savings and electricity leave it, and the salary arrives on 30 September
  check("lowest balance", /Lowest balance in the next 31 days Giro Thu, Sep 24, 2026, after Transfer ≈ €6,940.00/.test(t), t);
  check("balance after each payment", /Housing Thu, Oct 1, 2026 · Giro: €9,040.00/.test(t) && /Giro: €8,990.00 → Savings: €250.00/.test(t), t); check("no warning while there is enough", !/below zero/.test(await a.text()));
  await a.click("Add"); await a.click("Expense"); await a.type("#amount", "20000"); await pick(a, "#f-category", "Leisure"); await a.type("#f-date", "2026-09-30"); await a.click("Save"); await settle(a);
  check("warning, before the salary of that day", /Giro may fall below zero on Wed, Sep 30, 2026/.test(await a.text()), await a.text()); t = await list(a); check("lowest is below zero", /after Leisure ≈ -€13,060.00/.test(t), t); await a.js("document.querySelector('#toast').className=''; document.querySelector('#view').scrollTop = 9999; window.scrollTo(0, 9999)"); await a.shot("recur-outlook");
  await a.click("Add"); await a.click("Undo"); await settle(a); check("no warning after undo", !/below zero/.test(await a.text()), await a.text());

  // a month later
  await on(a, "2026-10-02"); check("added on opening", /Recurring entries added: 7/.test(await toast(a)), await toast(a)); check("reminder", /Recurring payments to confirm: 1/.test(await a.text()));
  check("balance a month later", await money(a) === "€9,070.00", await money(a)); check("savings", await money(a, "Savings") === "€250.00", await money(a, "Savings"));
  await on(a, "2026-10-02"); check("only once", await money(a) === "€9,070.00" && !/added/.test(await toast(a)));
  t = await list(a); check("to confirm", /To confirm Utilities Thu, Sep 10, 2026/.test(t), t); await a.shot("recur-confirm"); await a.js("[...document.querySelectorAll('#view .warn .row')][0].click()"); await sleep(200);
  check("filled in", await value(a, "#amount") === "80.00" && await value(a, "#f-date") === "2026-09-10" && await a.js("!document.querySelector('#f-repeat')")); await a.shot("recur-due"); await a.type("#amount", "95"); await a.click("Save"); await settle(a);
  check("confirmed with another amount", await money(a) === "€8,975.00" && !/To confirm/.test(await list(a)), await money(a));

  // skipping
  await on(a, "2026-10-12"); await list(a); await a.js("[...document.querySelectorAll('#view .warn .row')][0].click()"); await sleep(200); await a.click("Skip"); await settle(a); check("asks before skipping", dialogs.some(d => /Skip this payment/.test(d)));
  await on(a, "2026-10-12"); check("skipped for good", await money(a) === "€8,925.00" && !/To confirm/.test(await list(a)), await money(a));
  // deleting an added entry
  await a.click("History"); await a.js("[...document.querySelectorAll('#view .row')].find(r => /Giro → Savings/.test(r.innerText)).click()"); await sleep(200); check("no schedule on an added entry", await a.js("!document.querySelector('#f-repeat')")); await a.click("Delete entry"); await settle(a);
  await on(a, "2026-10-12"); check("a deleted one does not come back", await money(a) === "€8,975.00", await money(a));

  // dearer rent
  await list(a); await a.click("Housing"); check("rule in the form", await value(a, "#f-date") === "2026-07-01" && await value(a, "#amount") === "900.00"); await a.shot("recur-edit"); await a.type("#amount", "950"); await a.click("Save"); await settle(a);
  await on(a, "2026-11-02"); check("only later rents changed", await money(a) === "€10,875.00", await money(a));
  // a new schedule waits for open questions; pausing, resuming and deleting
  await on(a, "2026-11-10"); await list(a); await a.click("Utilities"); check("opens the due one first", await a.js("!!document.querySelector('#skip')")); await a.click("Cancel"); await a.js("[...document.querySelectorAll('#view .card:not(.warn) .row')].find(r => /Utilities Every|Utilities\\s+Every/.test(r.innerText)).click()"); await sleep(200);
  await a.type("#f-date", "2026-08-20"); await a.click("Save"); await settle(a); check("open question first", /Confirm or skip/.test(await toast(a)), await toast(a)); await a.click("Cancel");
  await a.js("[...document.querySelectorAll('#view .card:not(.warn) .row')].find(r => /Giro → Savings/.test(r.innerText)).click()"); await sleep(200); await a.click("Pause"); await settle(a); check("paused", /Paused/.test((await a.text()))); const before = await money(a, "Savings");
  await on(a, "2026-11-27"); check("nothing while paused", await money(a, "Savings") === before); await list(a); await a.js("[...document.querySelectorAll('#view .card:not(.warn) .row')].find(r => /Paused/.test(r.innerText)).click()"); await sleep(200); await a.click("Resume"); await settle(a);
  await on(a, "2026-11-27"); check("no payments for the pause", await money(a, "Savings") === before, `${before} ${await money(a, "Savings")}`);
  await list(a); await a.js("[...document.querySelectorAll('#view .card:not(.warn) .row')].find(r => /Salary/.test(r.innerText)).click()"); await sleep(200); await a.click("Delete recurring payment"); await settle(a); check("deleted", !/Salary/.test(await list(a)) && dialogs.some(d => /Entries it already added stay/.test(d)));
  // an old entry becomes recurring without the months since
  await a.click("Add"); await a.click("Expense"); await a.type("#amount", "12"); await pick(a, "#f-category", "Leisure"); await a.type("#f-date", "2026-03-20"); await a.click("Save"); await settle(a); const was = await money(a);
  await a.click("History"); await a.type("#view input.search", "Leisure"); await a.click("Leisure"); await pick(a, "#f-repeat", "year"); check("from then on", /Every year\. Next: Mon, Mar 22, 2027/.test(await hint(a)), await hint(a)); await a.click("Save"); await settle(a); check("no past ones", await money(a) === was);

  // the same file on a second device, both going on without each other
  await a.click("Backup"); await a.type("#password", "test-password-123"); await a.type("#password2", "test-password-123"); await a.click("Set password"); await sleep(900); await a.click("Download a copy"); let f; for (let i = 0; i < 60 && !f; i++) { await sleep(100); f = readdirSync(dl).find(x => x.endsWith(".moneyapp")); }
  renameSync(`${dl}/${f}`, `${dl}/first.moneyapp`); const b = last = await device(true); await on(b, "2026-12-02"); await b.file("Restore a backup", `${dl}/first.moneyapp`); await b.type("#open-password", "test-password-123"); await b.click("Open"); await b.click("Restore this backup"); await settle(b); await sleep(300);
  await on(a, "2026-12-02"); check("both add the same", await money(a) === await money(b), `${await money(a)} ${await money(b)}`); const sum = await money(b); await list(b); await b.shot("recur-dark");
  await b.click("Backup"); await b.click("Download a copy"); f = null; for (let i = 0; i < 60 && !f; i++) { await sleep(100); f = readdirSync(dl).find(x => x !== "first.moneyapp" && x.endsWith(".moneyapp")); }
  await a.click("Backup"); await a.file("Check or merge a file", `${dl}/${f}`); await sleep(600); check("nothing to merge", /Identical/.test(await a.text()) || /Merge into this app/.test(await a.text()), await a.text()); if (/Merge into/.test(await a.text())) { await a.click("Merge into this app"); await settle(a); } check("nothing twice", await money(a) === sum, await money(a));
  copyFileSync(`${dl}/${f}`, S + "/shots/recurring-phone.moneyapp");
  // a card that takes all it is owed from the account at the end of the month
  const c = last = await device(false); await on(c, "2026-12-25"); await c.type("#currency", "EUR"); await c.type("#account-name", "Giro"); await c.type("#account-start", "500"); await c.click("Start"); await settle(c); await sleep(300);
  await c.click("Accounts"); await c.type("#account-name", "Card"); await c.click("Add account"); await settle(c);
  const buy = async amount => { await c.click("Add"); await c.click("Expense"); await c.type("#amount", amount); await pick(c, "#f-category", "Leisure"); await pick(c, "#f-from", "Card"); await c.click("Save"); await settle(c); };
  await buy("450"); await c.click("Add"); await c.click("Transfer"); await pick(c, "#f-category", "Transfer"); await pick(c, "#f-from", "Giro"); await pick(c, "#f-to", "Card"); await pick(c, "#f-repeat", "last"); check("needs an amount at first", await c.js("!!document.querySelector('#amount') && !!document.querySelector('#f-ask')"));
  await c.js("document.querySelector('#f-owed').click()"); await sleep(200); check("no amount, always asked", await c.js("!document.querySelector('#amount') && !document.querySelector('#f-ask')") && /last working day, all that is owed.*Thu, Dec 31, 2026.*what Card owes/.test(await hint(c)), await hint(c)); await c.js("document.querySelector('#toast').className=''; document.querySelector('#f-next').scrollIntoView({block:'end'})"); await c.shot("recur-owed");
  await c.click("Save"); await settle(c); t = await list(c); check("takes what is owed", /Transfer Every month, on the last working day, all that is owed · Next: Thu, Dec 31, 2026 · Giro → Card ≈ €450.00/.test(t) && /Giro: €50.00 → Card: €0.00/.test(t), t); check("no warning while there is enough for the card", !/below zero/.test(await c.text()));
  await c.click("Accounts"); t = (await c.text()).replace(/\s+/g, " "); check("expected at month end", /Giro [^ ]*2026: ≈ €50.00 €500.00/.test(t) && /Total €50.00 Expected at month end ≈ €50.00 [^ ]*2026 · Known payments only, without everyday spending/.test(t) && /Next 31 days Transfer .*2026 ≈ €450.00 Recurring payments/.test(t), t); await c.js("document.querySelector('#toast').className=''"); await c.shot("recur-expected");
  await buy("70"); check("warning about the card", /Giro may fall below zero on Thu, Dec 31, 2026/.test(await c.text()), await c.text()); await list(c); await c.shot("recur-card");
  await on(c, "2027-01-04"); check("asks for the card", /Recurring payments to confirm: 1/.test(await c.text()), await c.text()); await buy("30"); await list(c); await c.js("[...document.querySelectorAll('#view .warn .row')][0].click()"); await sleep(200); check("without what was bought since", await value(c, "#amount") === "520.00" && await value(c, "#f-date") === "2026-12-31", await value(c, "#amount")); await c.click("Save"); await settle(c);
  check("card is paid", await money(c, "Card") === "-€30.00" && await money(c) === "-€20.00", await money(c, "Card")); t = await list(c); check("next time the rest", !/To confirm/.test(t) && /Jan 29, 2027 · Giro: -⁠€50.00 → Card: €0.00/.test(t), t);
  check("no errors in the page", !problems.length, problems.join("\n"));
} catch (e) { fails++; console.log("FAIL stopped:", e.stack, "\n" + await last?.text().catch(() => ""), problems.join("\n")); await last?.shot("stopped"); }
console.log(fails ? `${fails} failed` : "all passed");
stop(fails ? 1 : 0);
