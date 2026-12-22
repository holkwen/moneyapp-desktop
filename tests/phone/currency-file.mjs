// A file with several currencies from the PC, read by the phone app's code, changed there and saved for the PC. Args: file, dump of the PC, file to write
import assert from "node:assert/strict"; import { readFileSync, writeFileSync } from "node:fs"; import * as core from "../../../MoneyApp/core.js";
const [file, dump, out] = process.argv.slice(2), b = core.readHeader(readFileSync(file, "utf8")), key = await core.deriveKey("test-password-123", b.salt, b.iterations), d = await core.decryptBackup(b, key), want = JSON.parse(readFileSync(dump, "utf8"));
core.checkData(d); assert.equal(d.schema, 4); console.log("ok   valid for the phone");
const units = core.balances(d.entries, d), names = [...units.keys()].sort(), amounts = Object.fromEntries(names.map(n => [n, units.get(n) / 10 ** core.decimalsOf(core.currencyOf(n, d), d)]));
assert.deepEqual(amounts, Object.fromEntries(names.map(n => [n, want.balances[n]]))); assert.equal(names.length, Object.keys(want.balances).length); console.log("ok   same balances");
const worth = core.worth(d.entries, d); assert.deepEqual(Object.fromEntries(names.map(n => [n, worth.get(n) / 100])), Object.fromEntries(names.map(n => [n, want.worth[n]]))); console.log("ok   same values");
assert.equal(core.totals(d.entries, "", d.categories).expense / 100, want.expense); console.log("ok   same expenses");
const modified = core.stamp(""), n = Math.max(...d.entries.map(e => e.n)), entry = { date: "2026-12-20", time: "", category: "Transfer", subcategory: "", note: "", modified };
const phone = { ...d, currencies: core.noteRate(core.noteRate(d.currencies, "BTC", "2099-01-01", 90000), "ABC", "2026-12-20", 0.00000012, "Tokens"), accounts: { ...d.accounts, Tokens: { currency: "ABC", modified } },
  entries: [...d.entries, { ...entry, id: "p1", n: n + 1, cents: 90000, from: "Giro", to: "Wallet", toUnits: 1000000 }, { ...entry, id: "p2", n: n + 2, cents: 0, from: "", to: "Tokens", category: "Other income", toUnits: 512345600 }] };
const merged = core.merge(phone, d); core.checkData(merged); assert.equal(core.differences(merged, phone), 0); writeFileSync(out, await core.encryptBackup(merged, key)); console.log("ok   changed and saved");
