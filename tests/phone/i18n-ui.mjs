// Tests phone PWA localization: all 18 European languages (excluding Russian), locale completeness, auto-detect, and live switching in Edge.
import { SLOW } from "./page.mjs";
import { spawn } from "node:child_process";
import { rmSync, mkdirSync, readFileSync, readdirSync } from "node:fs";
import { fileURLToPath } from "node:url";

const out = (process.argv[3] ?? "tests/out").replaceAll("\\", "/"), profile = out + "/i18n-profile";
rmSync(profile, { recursive: true, force: true });
mkdirSync(profile, { recursive: true });
const APP = fileURLToPath(new URL("../../../MoneyApp", import.meta.url)).replaceAll("\\", "/");
const i18n = await import("file:///" + APP + "/i18n.js");

let failed = 0;
const check = (name, ok, info = "") => { if (!ok) failed++; console.log(`${ok ? "ok  " : "FAIL"} ${name} ${ok ? "" : info}`); };

// 1. Unit checks on i18n.js & all 17 locale JSON files
check("18 languages configured", i18n.LANGUAGES.length === 18, i18n.LANGUAGES.length);
check("Russian is excluded", !i18n.LANGUAGES.some(([c]) => c === "ru"));
check("ru-RU falls back to en", i18n.detect("ru-RU") === "en", i18n.detect("ru-RU"));
check("nb-NO maps to no", i18n.detect("nb-NO") === "no", i18n.detect("nb-NO"));
check("nn-NO maps to no", i18n.detect("nn-NO") === "no", i18n.detect("nn-NO"));
check("uk-UA maps to uk", i18n.detect("uk-UA") === "uk", i18n.detect("uk-UA"));
check("de-DE maps to de", i18n.detect("de-DE") === "de", i18n.detect("de-DE"));

const placeholders = s => [...s.matchAll(/\{\d+\}/g)].map(m => m[0]).sort().join(",");
const files = readdirSync(APP + "/locales").filter(f => f.endsWith(".json")).sort();
check("17 locale files exist", files.length === 17, files.length);
const ref = JSON.parse(readFileSync(APP + "/locales/de.json", "utf8"));
const refKeys = Object.keys(ref);
check("de locale has keys", refKeys.length >= 250, refKeys.length);
for (const [code] of i18n.LANGUAGES.filter(([c]) => c !== "en")) {
  const dict = JSON.parse(readFileSync(`${APP}/locales/${code}.json`, "utf8"));
  const missing = refKeys.filter(k => !(k in dict));
  const empty = refKeys.filter(k => !dict[k] || !dict[k].trim());
  const badPh = refKeys.filter(k => placeholders(k) !== placeholders(dict[k] ?? ""));
  check(`phone locale ${code} complete and valid`, !missing.length && !empty.length && !badPh.length, `missing=${missing.length} empty=${empty.length} badPh=${badPh.length}`);
}

// 2. Live browser check in Edge
const server = spawn(process.execPath, [APP + "/serve.mjs", "8155"], { stdio: "ignore" });
const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--remote-debugging-port=9355", "--user-data-dir=" + profile.replaceAll("/", "\\"), "--no-first-run", "--lang=en-US", "about:blank"], { stdio: "ignore" });
const sleep = ms => new Promise(r => setTimeout(r, ms));
const stop = code => { server.kill(); edge.kill(); process.exit(code); };
setTimeout(() => { console.log("TIMEOUT"); stop(1); }, 60000 * SLOW);

let wsUrl;
for (let i = 0; i < 40 && !wsUrl; i++) { try { wsUrl = (await (await fetch("http://127.0.0.1:9355/json/version")).json()).webSocketDebuggerUrl; } catch { await sleep(200); } }
const ws = new WebSocket(wsUrl); await new Promise(r => ws.onopen = r);
let id = 0; const wait = new Map();
ws.onmessage = m => { const d = JSON.parse(m.data); if (d.id && wait.has(d.id)) { const [a, b] = wait.get(d.id); wait.delete(d.id); d.error ? b(new Error(d.error.message)) : a(d.result); } };
const send = (method, params = {}, sessionId) => new Promise((a, b) => { wait.set(++id, [a, b]); ws.send(JSON.stringify({ id, method, params, sessionId })); });

async function open(locale) {
  const { browserContextId } = await send("Target.createBrowserContext");
  const { targetId } = await send("Target.createTarget", { url: "about:blank", browserContextId });
  const { sessionId: s } = await send("Target.attachToTarget", { targetId, flatten: true });
  for (const d of ["Page", "Runtime"]) await send(d + ".enable", {}, s);
  await send("Emulation.setLocaleOverride", { locale }, s);
  await send("Emulation.setUserAgentOverride", { userAgent: "test", acceptLanguage: locale }, s);
  const js = async e => { const r = await send("Runtime.evaluate", { expression: e, awaitPromise: true, returnByValue: true, userGesture: true }, s); if (r.exceptionDetails) throw new Error(e + " -> " + (r.exceptionDetails.exception?.description ?? r.exceptionDetails.text)); return r.result.value; };
  await send("Page.navigate", { url: "http://127.0.0.1:8155/" }, s);
  for (let i = 0; i < 40; i++) { if (await js("document.querySelector('#ui-language') !== null")) break; await sleep(150); }
  return { js };
}

try {
  const de = await open("de-DE");
  check("auto-detects German in browser", await de.js("document.documentElement.lang === 'de' && document.querySelector('h1').textContent === 'Willkommen'"), await de.js("document.documentElement.lang + ':' + document.querySelector('h1')?.textContent"));

  const ru = await open("ru-RU");
  check("Russian browser falls back to English", await ru.js("document.documentElement.lang === 'en' && document.querySelector('h1').textContent === 'Welcome'"), await ru.js("document.documentElement.lang + ':' + document.querySelector('h1')?.textContent"));

  // Live switch to Ukrainian and verify persistence across reload
  await ru.js("const sel = document.querySelector('#ui-language'); sel.value = 'uk'; sel.dispatchEvent(new Event('change', { bubbles: true }));");
  for (let i = 0; i < 40; i++) { if (await ru.js("document.documentElement.lang === 'uk'")) break; await sleep(150); }
  const ukTitle = await ru.js("document.documentElement.lang + ':' + document.querySelector('h1').textContent");
  check("live switch to Ukrainian updates DOM", ukTitle.startsWith("uk:") && !ukTitle.endsWith(":Welcome"), ukTitle);

  await ru.js("location.reload()");
  for (let i = 0; i < 40; i++) { if (await ru.js("document.querySelector('#ui-language') !== null && document.documentElement.lang === 'uk'")) break; await sleep(150); }
  check("language choice persists after reload", await ru.js("document.documentElement.lang === 'uk' && document.querySelector('#ui-language').value === 'uk'"));
} finally {
  console.log(`failures ${failed}`);
  stop(failed ? 1 : 0);
}
