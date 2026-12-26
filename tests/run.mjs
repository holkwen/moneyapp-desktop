// Runs all tests of MoneyApp Desktop and of the phone app:  node tests/run.mjs
// They only use throwaway copies and a separate settings folder, never your MoneyApp file. Results and pictures go to tests/out.
import { spawn } from "node:child_process";
import { mkdirSync, rmSync, readdirSync, readFileSync, copyFileSync, cpSync, existsSync, writeFileSync } from "node:fs";
import { writeSample, writeEnglish } from "./sample.mjs";
import { availableParallelism } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url)).replaceAll("\\", "/"), data = here + "/out/sample";
const phone = resolve(here, "../../MoneyApp").replaceAll("\\", "/"), out = here + "/out", shots = out + "/shots", dotnet = "C:/Program Files/dotnet/dotnet.exe", password = "test-password-123";
const find = (folder, pattern) => { const f = readdirSync(folder).filter(x => pattern.test(x)).sort().at(-1); if (!f) throw new Error(`No file like ${pattern} in ${folder}`); return `${folder}/${f}`; };
const run = (program, args, options = {}) => new Promise(done => {
  let text = "";
  const p = spawn(program, args, { windowsHide: true, timeout: 150_000 * (process.env.CI ? 3 : 1), ...options });
  for (const s of [p.stdout, p.stderr]) s.on("data", d => { text += d; });
  p.on("error", e => done({ code: 1, text: String(e) }));
  p.on("close", code => done({ code: code ?? 1, text }));
});

rmSync(out, { recursive: true, force: true });
mkdirSync(shots, { recursive: true });
writeSample(data);
const dollars = out + "/sample-usd"; writeEnglish(dollars);
const csv = find(data, /^AndroMoney.*\.csv$/), brokers = [find(data, /^Wald_Depot\.csv$/), find(data, /^Sonnen_Broker\.csv$/)], banks = [find(data, /^Musterbank_2025\.csv$/), find(data, /^Musterbank_2026\.csv$/)], blue = find(data, /^Blaue_Karte\.csv$/), red = find(data, /^Rote_Karte\.csv$/);
const expected = JSON.parse(readFileSync(data + "/expected.json", "utf8"));
let failed = 0;
const report = (name, { code, text }) => {
  writeFileSync(`${out}/${name}.log`, text);
  const bad = text.split(/\r?\n/).filter(l => /^FAIL|^DIFF|TIMEOUT|Unhandled/.test(l)), ok = code === 0 && !bad.length;
  if (!ok) failed++;
  console.log(`${ok ? "ok  " : "FAIL"} ${name} (${text.split("\n").filter(l => l.startsWith("ok")).length} checks)`, bad.slice(0, 5).map(l => "\n       " + l.slice(0, 250)).join(""));
  if (!ok && process.env.GITHUB_ACTIONS) for (const l of bad.length ? bad.slice(0, 5) : ["stopped after: " + text.trim().split("\n").at(-1)]) console.log(`::error title=${name}::${l.slice(0, 500).trim()}`); // shown on the page of the run
};

const groups = JSON.stringify(expected.groups); // an export does not say what categories mean
const files = { t: shots + "/t", e: shots + "/e", c: shots + "/c", r: shots + "/r", v: shots + "/v", h: shots + "/h", money: out + "/money" };
await Promise.all(Object.entries(files).map(async ([n, f]) => report("rules-" + n, await run(process.execPath, ["test.mjs", csv, f + ".moneyapp", password, groups], { cwd: phone }))));
report("rules-usd", await run(process.execPath, ["test.mjs", find(dollars, /^AndroMoney.*\.csv$/), shots + "/usd.moneyapp", password, readFileSync(dollars + "/groups.json", "utf8")], { cwd: phone, env: { ...process.env, MONEYAPP_FILE_VERSION: "1" } })); // for the pictures of the guide; an uncompressed file of version 1, as older versions wrote
report("test-key", await run("C:/Program Files/Git/usr/bin/openssl.exe", ["req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", "/CN=script.google.com", "-keyout", out + "/k.pem", "-out", out + "/c.pem"], { env: { ...process.env, MSYS_NO_PATHCONV: "1" } })); // for the stand-in of Google's server
cpSync(phone, out + "/appcopy", { recursive: true, filter: f => !/[\\/]\.git([\\/]|$)/.test(f) });
// The phone app in a real browser, next to the tests of the desktop app. Those at the end wait for a file that one of these makes.
const needs = { "cat-ui": "catt", "income-ui": "rect" }, made = { catt: Promise.withResolvers(), rect: Promise.withResolvers() };
const queue = ["sync-ui", "start-ui", "ui", "upd-ui", "tabs-ui", "currency-ui", "recur-ui", "i18n-ui", "cat-ui", "income-ui"]; // two browsers at a time, more make the waiting times unreliable
const phoneTest = async n => { await made[needs[n]]?.promise; report(n, await run(process.execPath, [`${here}/phone/${n}.mjs`, csv, out])); };
const worker = async () => { for (let n; (n = queue.shift());) await phoneTest(n); };
const browsers = Promise.all([worker(), worker()]);
const build = await run(dotnet, ["msbuild", "all.proj", "-restore", "-m", "-v:q", "-nologo"], { cwd: here + "/desktop", env: { ...process.env, DOTNET_NOLOGO: "1" } });
if (build.code) { report("build", build); console.log(build.text.split("\n").filter(l => / error /.test(l)).slice(0, 8).join("\n")); process.exit(1); }
const desktop = (n, ...args) => { const settings = join(out, "settings-" + n); cpSync(here + "/rules/banks", settings + "/bank-rules", { recursive: true }); cpSync(here + "/rules/brokers", settings + "/broker-rules", { recursive: true }); return run(`${here}/desktop/${n}/bin/Release/net10.0-windows/${n}.exe`, args, { env: { ...process.env, MONEYAPP_DESKTOP_SETTINGS: settings, MONEYAPP_DESKTOP_LANGUAGE: "en" } }); };
const old = [data + "/old-export.txt", data + "/encrypted.db.txt"];
const jobs = {
  catt: [files.c + ".moneyapp", shots], rect: [files.r + ".moneyapp", shots, ...brokers, csv, data + "/expected.json", phone + "/invested-cases.json"], // first, as the phone's tests wait for them
  harness: [csv, ...old, shots, files.money + ".moneyapp", password, data + "/expected.json"], newt: [shots], curt: [shots], recurt: [shots, phone + "/recurring-cases.json"], guidet: [shots + "/usd.moneyapp", password, shots, dollars + "/Musterbank_2025.csv", dollars + "/Musterbank_2026.csv"], loct: [shots],
  bankt: [csv, shots, ...banks], editt: [files.e + ".moneyapp", shots, ...banks], invt: [csv, shots, ...brokers, ...banks],
  hellot: [files.h + ".moneyapp", shots], pricet: ["fake", shots, csv, ...brokers], askt: [shots, csv, blue], visat: [csv, shots, files.v + ".moneyapp", blue, red, String(expected.cardEnd), ...banks], tradet: [shots, csv, ...brokers], rulet: [csv, shots, banks[0]],
};
// All at once on a big PC. On a small one the programs would starve each other until their dialogs look stuck.
const left = Object.entries(jobs), window = async () => { for (let job; (job = left.shift());) { report(job[0], await desktop(job[0], ...job[1])); made[job[0]]?.resolve(); } };
await Promise.all(Array.from({ length: Math.max(2, availableParallelism() - 2) }, window));

// the phone app in a real browser, partly with files the desktop app has just saved
const same = async (name, file) => { const dump = `${out}/${name}.json`, d = await desktop("rect", "dump", file, dump); report(name, d.code ? d : await run(process.execPath, [here + "/phone/parity.mjs", file, dump])); };
report("new-file", await run(process.execPath, [here + "/phone/new-file.mjs", shots + "/new-for-phone.moneyapp", here + "/../NewFile.cs"]));
report("currency-file", await run(process.execPath, [here + "/phone/currency-file.mjs", shots + "/currencies.moneyapp", shots + "/currencies.json", shots + "/currencies-phone.moneyapp"]));
report("currency-back", await desktop("curt", "read", shots + "/currencies-phone.moneyapp"));
const recurring = async () => { await browsers; report("recurring-file", await run(process.execPath, [here + "/phone/recurring-file.mjs", shots + "/recurring-pc.moneyapp", shots + "/recurring-pc.json", shots + "/recurring-phone.moneyapp", shots + "/recurring-phone.json"])); report("recurring-back", await desktop("recurt", "read", shots + "/recurring-phone.moneyapp", shots + "/recurring-phone.json")); };
await Promise.all([browsers, recurring(), same("parity", shots + "/r.moneyapp.records"), phoneTest("rec-ui")]);
const back = shots + "/r-phone.moneyapp"; // trades entered on the phone
if (existsSync(back)) { await same("parity-phone", back); copyFileSync(back, shots + "/r-phone2.moneyapp"); report("phone-trades", await desktop("rect", "phone", shots + "/r-phone2.moneyapp")); } else { failed++; console.log("FAIL the phone saved no file"); }
console.log(failed ? `${failed} failed, see ${out}` : "everything passed");
process.exit(failed ? 1 : 0);
