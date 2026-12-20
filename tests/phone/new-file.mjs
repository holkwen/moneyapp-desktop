// The phone app's code reads a file made on the PC. Args: file, NewFile.cs
import assert from "node:assert/strict"; import { readFileSync } from "node:fs"; import * as core from "../../../MoneyApp/core.js";
const [file, source] = process.argv.slice(2), b = core.readHeader(readFileSync(file, "utf8")), d = await core.decryptBackup(b, await core.deriveKey("test-password-123", b.salt, b.iterations));
core.checkData(d); console.log("ok   valid for the phone");
assert.deepEqual(d.categories, core.STARTER); console.log("ok   same starter categories");
assert.deepEqual(core.totals(d.entries, "", d.categories), { income: 0, expense: 1500, investment: 5000 }); assert.equal(core.balances(d.entries).get("Giro"), -129950); console.log("ok   same totals");
assert.equal(core.differences(core.merge(d, core.bundle("EUR", [], {}, core.STARTER)), d), 0); console.log("ok   merges with a phone that is new, too");
assert.deepEqual(/Currencies = \[(.*?)\]/.exec(readFileSync(source, "utf8"))[1].replaceAll('"', "").split(", "), core.CURRENCIES); console.log("ok   same currencies");
