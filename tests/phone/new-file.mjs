// The phone app's code reads a file made on the PC. Args: file, NewFile.cs
import assert from "node:assert/strict"; import { readFileSync } from "node:fs"; import * as core from "../../../MoneyApp/core.js";
const [file, source] = process.argv.slice(2), b = core.readHeader(readFileSync(file, "utf8")), d = await core.decryptBackup(b, await core.deriveKey("test-password-123", b.salt, b.iterations));
core.checkData(d); console.log("ok   valid for the phone");
assert.equal(b.version, 2, "the PC compresses the file"); console.log("ok   compressed file from the PC");
assert.deepEqual(d.categories, core.STARTER); console.log("ok   same starter categories");
assert.deepEqual(core.totals(d.entries, "", d.categories), { income: 0, expense: 1500, investment: 5000 }); assert.equal(core.balances(d.entries).get("Giro"), -129950); console.log("ok   same totals");
assert.equal(core.differences(core.merge(d, core.bundle("EUR", [], {}, core.STARTER)), d), 0); console.log("ok   merges with a phone that is new, too");
assert.deepEqual(/Currencies = \[(.*?)\]/.exec(readFileSync(source, "utf8"))[1].replaceAll('"', "").split(", "), core.CURRENCIES); console.log("ok   same currencies");
const table = text => /STARTER TABLE BEGIN[\s\S]*?\n(Groceries\|[\s\S]*?)\r?\n[^\n]*(?:"""|`)/.exec(text)[1].replaceAll("\r", "").trim();
assert.equal(table(readFileSync(source, "utf8")), table(readFileSync(new URL("../../../MoneyApp/core.js", import.meta.url), "utf8"))); console.log("ok   same starter names in all languages");
const codes = core.LANGUAGES.slice(1).map(([c]) => c);
for (const c of codes) {
  const names = Object.keys(core.STARTER).map(k => core.STARTER_NAMES[k][c]);
  assert.ok(names.every(n => n && n.trim() === n), c); assert.equal(new Set(names).size, names.length, `${c}: two starter categories with one name`);
}
console.log(`ok   starter categories named in ${codes.length} languages`);
const shown = (language, app) => Object.keys(core.STARTER).map(core.labels([], core.STARTER, language, app).category);
assert.equal(shown("", "fr")[0], "Courses"); assert.equal(shown("de", "fr")[0], "Lebensmittel"); assert.equal(shown("en", "pl")[0], "Groceries");
assert.equal(core.labels([], { ...core.STARTER, Groceries: { ...core.STARTER.Groceries, names: { "": "Food shop" } } }, "", "fr").category("Groceries"), "Food shop");
console.log("ok   starter categories follow the app's language unless renamed");
