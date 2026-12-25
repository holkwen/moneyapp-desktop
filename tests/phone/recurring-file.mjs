// Recurring payments in a file from the PC, read by the phone app's code; and a file from the phone, described for the PC. Args: file from the PC, its dump, file from the phone, dump to write
import assert from "node:assert/strict"; import { readFileSync, writeFileSync } from "node:fs"; import * as core from "../../../MoneyApp/core.js"; import * as recur from "../../../MoneyApp/recur.js";
const [pc, dump, phone, out] = process.argv.slice(2);
const open = async file => { const b = core.readHeader(readFileSync(file, "utf8")); return core.decryptBackup(b, await core.deriveKey("test-password-123", b.salt, b.iterations)); };
const describe = (d, today) => { const line = p => `${p.id} ${p.date}`; return { today, balances: Object.fromEntries([...core.balances(d.entries, d)].map(([k, v]) => [k, v / 100])),
  due: recur.due(d.recurring, d.entries, d.deleted, today, d.currency).map(line), upcoming: recur.outlook(d.recurring, d.entries, d.deleted, d, today, d.currency).moves.map(m => `${line(m)} ${m.fromAfter ?? ""} ${m.toAfter ?? ""}`) }; };
const d = await open(pc), want = JSON.parse(readFileSync(dump, "utf8")), got = describe(d, want.today); assert.equal(d.schema, 5); console.log("ok   valid for the phone");
for (const part of ["balances", "due", "upcoming"]) { assert.deepEqual(got[part], want[part]); console.log("ok   same " + part); } assert.ok(want.due.length > 5);
assert.equal(core.differences(core.merge(d, d), d), 0); console.log("ok   merging keeps it");
writeFileSync(out, JSON.stringify(describe(await open(phone), "2027-03-15"))); console.log("ok   file from the phone described");
