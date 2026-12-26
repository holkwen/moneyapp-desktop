// Writes an invented household for the tests: an AndroMoney export, and matching exports of a bank, two cards and two brokers.
//   node tests/sample.mjs [folder]
// Everything here is made up by a seeded random generator, so the files are the same every time. Only the ISINs and names of the
// securities are real; their prices are not. expected.json has the totals, added up here independently of the apps.
import { mkdirSync, writeFileSync } from "node:fs";
import { pathToFileURL } from "node:url";

const BANK = "DE00000000000000000001", END = "2026-12-19";
const day = (date, n) => new Date(Date.parse(date) + n * 864e5).toISOString().slice(0, 10), weekday = d => new Date(d).getUTCDay();
const german = cents => (cents < 0 ? "-" : "") + Math.floor(Math.abs(cents) / 100).toString().replace(/\B(?=(\d{3})+$)/g, ".") + "," + String(Math.abs(cents) % 100).padStart(2, "0");
const plain = cents => (cents / 100).toFixed(2), dotted = d => d.split("-").reverse().join("."), shortDate = d => dotted(d).replace(/\d\d(\d\d)$/, "$1");

export function sample() {
  let seed = 20261219;
  const random = () => { seed = (seed + 0x6d2b79f5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  const between = (a, b) => Math.round(a + random() * (b - a)), pick = list => list[Math.floor(random() * list.length)], chance = p => random() < p;

  const entries = [], bank = [], blue = [], red = [], tr = [], sc = [];
  const put = (date, cents, category, sub, from, to, note = "") => { if (date <= END) entries.push({ date, time: `${between(8, 20)}${String(between(0, 59)).padStart(2, "0")}`, cents, category, sub, from, to, note }); };
  const book = (date, cents, payee, purpose, text = "") => { if (date >= "2025-01-02" && date <= END) bank.push({ date, cents, payee, purpose, text: text || `${payee} ${purpose}` }); };
  const G = "Girokonto", V = "Blaue Karte", S = "Rote Karte", T = "Wald Depot", C = "Sonnen Broker";
  /** Paid from the bank account and entered correctly. */
  const pay = (date, cents, category, sub, payee, purpose) => { put(date, cents, category, sub, G, ""); book(day(date, between(0, 2)), -cents, payee, purpose); };
  const move = (date, cents, to, payee, purpose) => { put(date, cents, "Umbuchung", "", G, to); book(date, -cents, payee, purpose); };

  // ---- purchases with the two cards and cash ----
  const shops = [["Essen und Trinken", "Lebensmittel", "Frischmarkt Muster", 900, 7500, 10], ["Essen und Trinken", "Lebensmittel", "Biohof Beispiel", 500, 3000, 4], ["Essen und Trinken", "Restaurant", "Gasthaus Probe", 1500, 6500, 3],
    ["Haushalt", "Reinigungsmittel", "Drogerie Test", 400, 2500, 3], ["Auto", "Kraftstoff", "Tankstelle Nord", 3000, 8000, 2], ["Unterhaltung", "Kino", "Kino Palast", 900, 2800, 1], ["Hobbys", "Bücher", "Buchladen Eins", 800, 4000, 1], ["Sport", "", "Sporthalle", 600, 2000, 1], ["Kleidung", "Schuhe", "Schuhhaus Zwei", 3000, 12000, 1]];
  const bag = shops.flatMap(s => Array(s[5]).fill(s)), bills = new Map();
  const charge = (date, cents) => bills.set(date.slice(0, 7), (bills.get(date.slice(0, 7)) ?? 0) + cents);
  const onVisa = (date, cents, shop, fee = false) => { put(date, cents, shop[0], shop[1], V, ""); charge(date, cents); if (date >= "2026-07-01") blue.push({ date, cents: -(fee ? Math.floor((cents * 1015 + 500) / 1000) : cents), text: shop[2] }); };
  for (let d = "2024-01-02"; d <= END; d = day(d, 1)) {
    for (let i = chance(.75) ? 1 : 0; i > 0; i -= chance(.7) ? 1 : 0) { const s = pick(bag); onVisa(d, between(s[3], s[4]), s); }
    if (chance(.2)) put(d, between(150, 1200), "Essen und Trinken", chance(.5) ? "Brot" : "Getränke", "Cash", "");
    if (chance(.02)) put(d, between(500, 3000), "hobbys", "", "Cash", "", "other spelling on purpose");
    if (d >= "2026-04-10" && chance(.4)) {
      const s = pick(bag.slice(0, 20)), cents = between(700, 4500), back = Math.floor((cents * 75 + 5000) / 10000);
      put(d, cents, s[0], s[1], S, ""); red.push({ date: d, cents: -(cents - back), text: `${s[2].padEnd(20)}Musterstadt  DE${chance(.5) ? ` Bonus   ${german(back)} EUR+` : ""}` });
    }
  }
  for (const [d, what, cents] of [["2026-09-10", "Boulangerie", 1250], ["2026-09-11", "Musée", 3000], ["2026-09-11", "Métro", 845], ["2026-09-12", "Souvenirs", 2199]]) onVisa(d, cents, ["Reisen", "", what + " Paris"], true);

  // ---- every month ----
  let income = 310000;
  for (let m = "2024-01"; m <= "2026-12"; m = day(m + "-28", 7).slice(0, 7)) {
    const on = n => `${m}-${String(n).padStart(2, "0")}`, month = Number(m.slice(5));
    if (month === 1) income += 9000;
    put(on(1), income, "Einkommen", "Gehalt", "", G); book(on(1), income, "Muster GmbH", "Gehalt");
    pay(on(3), 98000, "Wohnen und Nebenkosten", "Miete", "Hausverwaltung Beispiel", "Miete Wohnung 1");
    if (m !== "2026-02") pay(on(8), 8600, "Wohnen und Nebenkosten", "Strom", "Stadtwerke Musterstadt", "Abschlag Strom");
    if (m !== "2026-06") pay(on(12), 1999, "Wohnen und Nebenkosten", "Mobilfunk", "Mobilfunk Beispiel", "Rechnung");
    if (month % 3 === 0) pay(on(14), 21350, "Auto", "Versicherung", "Versicherung Muster", "Beitrag");
    const last = day(on(1), -1).slice(0, 7);
    if (bills.get(last)) { move(on(5), bills.get(last), V, "Monatsrechnung", "Kreditkarte"); if (on(5) >= "2026-07-01" && on(5) <= END) blue.push({ date: on(5), cents: bills.get(last), text: "Monatsrechnung" }); }
    move(on(17), 10000, "Cash", "Geldautomat", "Auszahlung");
    if (m >= "2026-04") { move(on(21), 25000, S, "Rote Karte", "Karte aufladen"); if (on(21) <= END) red.push({ date: on(21), cents: 25000, text: `400000XXXXXX0000 AUFLADUNG.${month}` }); }
    if (month % 4 === 0) { const back = between(1500, 6000); put(on(22), back, "Erstattungen", "Warenrückgabe", "", G); book(on(22), back, "Schuhhaus Zwei", "Rückgabe"); }
  }

  // ---- mistakes the bank check has to find ----
  for (const [d, cents, what] of [["2026-03-10", 1234, "Schlüsseldienst"], ["2026-04-15", 4563, "Blumen Beispiel"], ["2026-05-19", 3318, "Reinigung Express"]]) { put(d, cents, "Haushalt", "Dienstleistungen", V, ""); book(d, -cents, what, "Karte"); } // entered for the wrong account
  put("2026-04-27", 4530, "Gesundheit", "Medikamente", G, ""); book("2026-04-27", -5430, "Apotheke am Platz", "Karte"); // two digits swapped
  put("2026-05-06", 7777, "Geschenke", "", G, ""); book("2026-05-13", -7777, "Geschenkeladen", "Karte"); // a week off
  book("2026-06-12", -1999, "Mobilfunk Beispiel", "Rechnung"); // not entered, but known
  book("2026-06-24", 1790, "Buchversand Beispiel", "Gutschrift"); // not entered, new
  for (let i = 0; i < 2; i++) put("2026-02-08", 8600, "Wohnen und Nebenkosten", "Strom", G, ""); book("2026-02-08", -8600, "Stadtwerke Musterstadt", "Abschlag Strom"); // entered twice
  put("2026-07-09", 2345, "Geschenke", "", G, ""); // never paid from this account
  put("2026-07-14", 3000, "Essen und Trinken", "Lebensmittel", G, ""); put("2026-07-14", 5000, "Umbuchung", "", G, "Cash"); book("2026-07-14", -8000, "Frischmarkt Muster", "Einkauf", "Kartenzahlung Bargeld 50,00 EUR"); // cash at the checkout, entered in two parts

  // ---- brokers ----
  const trade = (date, time, category, type, sec, shares, price, amount, fee = 0, tax = 0, more = {}) => tr.push({ date, time, category, type, sec, shares, price, amount, fee, tax, ...more });
  const line = (date, time, type, text, sec, shares, price, amount, tax = 0) => sc.push({ date, time, type, text, sec, shares, price, amount, tax });
  const sap = ["DE0007164600", "SAP"], siemens = ["DE0007236101", "Siemens"], cola = ["US1912161007", "Coca-Cola"], asml = ["NL0010273215", "ASML"], world = ["IE00BK5BQT80", "Vanguard FTSE All-World"], emerging = ["IE00BKM4GZ66", "iShares Core MSCI EM IMI"];
  const toBroker = (date, cents, account) => move(date, cents, account, account, "Einzahlung");
  toBroker("2025-02-03", 300000, T); trade("2025-02-03", "09:00:00", "MONEY", "PAID_IN", null, 0, 0, 300000, 0, 0, { text: "Einzahlung", partner: "Max Muster", iban: BANK });
  for (const [d, s, n, p] of [["2025-02-05", sap, 4, 24500], ["2025-03-11", siemens, 5, 21020], ["2025-06-12", cola, 12, 6130], ["2025-10-08", sap, 2, 23140], ["2026-03-17", siemens, 3, 22210]]) trade(d, "10:30:00", "ORDERS", "BUY", s, n, p, -n * p, 100);
  for (const [d, s, n, each] of [["2025-05-20", sap, 4, 235], ["2025-07-01", cola, 12, 44], ["2025-12-15", cola, 12, 44], ["2026-05-19", sap, 6, 250], ["2026-07-01", cola, 12, 46], ["2026-12-15", cola, 12, 46]]) trade(d, "08:00:00", "MONEY", "DIVIDEND", s, n, each, n * each, 0, Math.round(n * each * .26));
  trade("2026-12-02", "11:15:00", "ORDERS", "SELL", siemens, -2, 24300, 48600, 100, 840);
  toBroker("2025-04-01", 500000, C); line("2025-04-01", "09:00:00", "Payment in", "Einzahlung", null, 0, 0, 500000); line("2025-04-02", "09:00:00", "To savings", "Savings", null, 0, 0, -360000);
  line("2025-04-03", "10:00:00", "Purchase", asml[1], asml, 2, 61000, -122000); line("2025-11-12", "10:00:00", "Sale", asml[1], asml, 2, 80500, 161000, 9100); line("2025-11-14", "09:00:00", "To savings", "Savings", null, 0, 0, -150000);
  let pEm = 3150, pWorld = 11800;
  for (let m = "2025-04"; m <= "2026-12"; m = day(m + "-28", 7).slice(0, 7)) {
    const on = n => `${m}-${n}`;
    if (m > "2025-04") toBroker(on("02"), 20000, T), trade(on("02"), "09:00:00", "MONEY", "PAID_IN", null, 0, 0, 20000, 0, 0, { text: "Einzahlung", partner: "Max Muster", iban: BANK });
    const i = between(300, 700); trade(on("01"), "06:00:00", "MONEY", "INTEREST", null, 0, 0, i); put(on("01"), i, "Einkommen", "Zinsen", "", T);
    const j = between(500, 900); put(on("15"), j, "Einkommen", "Zinsen", "", C); // on the savings account, which the broker's export leaves out
    for (const [paid, bought, s, cents, price] of [["16", "20", emerging, 10000, pEm = Math.round(pEm * (1.0 + random() * .025))], ["25", "27", world, 5000, pWorld = Math.round(pWorld * (1.0 + random() * .025))]]) { // savings plans: collected first, then bought
      put(on(paid), cents, "Geldanlage", "Fonds", G, ""); book(on(paid), -cents, C, "Sparplan");
      if (on(paid) <= "2026-12-15") line(on(paid), "02:00:00", "Payment in", "Sparplan", null, 0, 0, cents), line(on(bought), "12:00:00", "Plan purchase", s[1], s, (cents / price).toFixed(6), price, -cents);
    }
  }
  line("2026-12-15", "03:00:00", "Interest", "Zinsen", null, 0, 0, 41);

  // ---- the files ----
  const byDate = (a, b) => a.date < b.date ? -1 : a.date > b.date ? 1 : 0, quote = x => /[",\n]/.test(x) ? `"${x.replaceAll('"', '""')}"` : x, files = {};
  entries.sort(byDate);
  const openings = { Cash: 8000, [G]: 420000, [V]: 0, [S]: -5000, [T]: 0, [C]: 0 }, header = "Id,Währung,Betrag,Kategorie,Unterkategorie,Datum,Ausgaben,Einnahmen,Bemerkung,Periodic,Projekt,Zahlungsempfänger,uid,Zeit";
  const rows = Object.entries(openings).map(([a, c], i) => [i + 1, "EUR", plain(Math.abs(c)), "SYSTEM", "INIT_AMOUNT", "10100101", c < 0 ? a : "", c < 0 ? "" : a, "", "", "", "", "open-" + i, "0", ""]);
  for (const [i, e] of entries.entries()) rows.push([i + 101, "EUR", plain(e.cents), e.category, e.sub, e.date.replaceAll("-", ""), e.from, e.to, e.note, "", "", "", "sample-" + i, e.time, ""]);
  files["AndroMoney - sample.csv"] = `Google Documents,AndroMoney,2026/12/19,,,,,,,,,,,,\n${header},status\n` + rows.map(r => r.map(x => quote(String(x))).join(",")).join("\n") + "\n";
  files["old-export.txt"] = `Google Documents,AndroMoney,2023/10/01,,,,,,,,,,,\n${header}\n1,EUR,12.5,Essen und Trinken,Brot,20230905,Cash,,,,,,old-1,0\n`; // older versions had no status
  files["encrypted.db.txt"] = Buffer.from(Array.from({ length: 256 }, () => between(0, 255)));

  // the bank prints its balance at the end of each quarter; before the files begin, app and bank agree
  bank.sort(byDate);
  const at = (account, until) => openings[account] + entries.filter(e => e.date <= until).reduce((s, e) => s + (e.to === account ? e.cents : 0) - (e.from === account ? e.cents : 0), 0);
  const begin = at(G, "2025-01-01") - bank.filter(b => b.date <= "2025-01-01").reduce((s, b) => s + b.cents, 0);
  for (const year of ["2025", "2026"]) {
    const lines = bank.filter(b => b.date.startsWith(year)).map(b => [b.date, b.cents, b]);
    for (const q of ["03-31", "06-30", "09-30", "12-31"]) if (`${year}-${q}` <= END) { const d = `${year}-${q}`, sum = begin + bank.filter(b => b.date <= d).reduce((s, b) => s + b.cents, 0); if (sum < 0) throw new Error("The bank account is overdrawn"); lines.push([d, 0, { payee: "", purpose: "", text: `Endstand ${german(sum)} EUR` }]); }
    files[`Musterbank_${year}.csv`] = "\ufeffTag;Wert;Art;Text;Umsatz;Währung;Eigene IBAN;Gruppe;Von;An;Zweck\n"
      + lines.reverse().map(([d, c, b]) => [dotted(d), dotted(d), "", b.text, german(c), "EUR", BANK, "", c > 0 ? b.payee : "", c > 0 ? "" : b.payee, b.purpose].join(";")).join("\n") + "\n";
  }
  const card = blue.sort(byDate).reverse().map((v, i) => `${dotted(v.date)} ;${10 + i % 10}:${10 + i % 50} Uhr;************0000;${v.text};x;y;${v.cents > 0 ? "+" : ""}${german(v.cents)} €;0`);
  files["Blaue_Karte.csv"] = Buffer.from(`;;;;;;;\nBlaue Karte - Buchungen ;;;;;;;\nKonto:;${BANK};;;;;;\nTag;Uhrzeit;Nummer;Laden;Art;Unterart;Summe;Bonus\n;;;;;;;\n${card.join("\n")}\n`.replaceAll("€", "\x80"), "latin1");
  const spk = (d, text, c) => [`4000********0000`, shortDate(d), shortDate(d), "", text, "", "", c, "EUR", "fertig"].map(x => `"${x}"`).join(";");
  files["Rote_Karte.csv"] = `"Karte";"Gebucht";"Wert";"Art";"Text";"Kennung";"Gegenkonto";"Betrag";"Einheit";"Stand"\n` + red.sort(byDate).reverse().map(x => spk(x.date, x.text, x.cents)).join("\n") + "\n" + spk("2026-04-09", "Anfangsstand der alten Karte", -5000) + "\n";
  const when = (a, b) => (a.date + a.time < b.date + b.time ? -1 : 1), num = c => c === 0 ? "" : plain(c);
  files["Wald_Depot.csv"] = '"moment","day","area","action","title","isin","units","rate","sum","charge","levy","note","ref","who","who_account"\n'
    + tr.filter(t => t.date <= "2026-12-18").sort(when).map((t, i) => [`${t.date}T${t.time}.000Z`, t.date, t.category, t.type, t.sec?.[1] ?? "", t.sec?.[0] ?? "", t.shares || "", num(t.price), plain(t.amount), num(-t.fee), num(-t.tax), t.text ?? "", "sample-" + i, t.partner ?? "", t.iban ?? ""].map(x => `"${x}"`).join(",")).join("\n") + "\n";
  files["Sonnen_Broker.csv"] = "day;clock;state;number;note;class;kind;isin;units;rate;sum;charge;levy;currency\n"
    + sc.sort(when).reverse().map((t, i) => [t.date, t.time, "Done", `S${i}`, t.text, t.sec ? "Paper" : "Money", t.type, t.sec?.[0] ?? "", String(t.shares || "").replace(".", ","), t.price ? german(t.price) : "", german(t.amount), "0,00", t.tax ? german(t.tax) : "0,00", "EUR"].join(";")).join("\n") + "\n";

  // ---- what the apps should find ----
  const groups = { "Erstattungen": "refund", "Geldanlage": "investment" }, years = {}, balances = {};
  for (const a of Object.keys(openings)) balances[a] = at(a, END) / 100;
  for (const e of entries) {
    if (e.from && e.to) continue;
    const y = years[e.date.slice(0, 4)] ??= { income: 0, expense: 0, invested: 0 }, group = groups[e.category];
    if (e.to) group === "refund" ? y.expense -= e.cents : y.income += e.cents; else group === "investment" ? y.invested += e.cents : y.expense += e.cents;
  }
  // purchases less sales at the brokers, which contain the savings plans that were entered, but not the last one: it is newer than the export
  for (const y of Object.keys(years)) {
    const at1 = tr.filter(t => ["BUY", "SELL"].includes(t.type) && t.date.startsWith(y) && t.date <= "2026-12-18"), at2 = sc.filter(t => ["Purchase", "Plan purchase", "Sale"].includes(t.type) && t.date.startsWith(y));
    years[y].withBrokers = -at1.reduce((s, t) => s + t.amount - t.fee - t.tax, 0) - at2.reduce((s, t) => s + t.amount, 0) /* the tax is already taken off there */ + (y === "2026" ? 10000 : 0);
    // the interest of the first broker was entered, its dividends were not; the second one pays 0.41 that was not entered
    years[y].incomeWithBrokers = years[y].income + tr.filter(t => t.type === "DIVIDEND" && t.date.startsWith(y)).reduce((s, t) => s + t.amount - t.tax, 0) + (y === "2026" ? 41 : 0);
  }
  for (const y of Object.values(years)) for (const k of Object.keys(y)) y[k] /= 100;
  const expected = { entries: entries.length, openings: Object.keys(openings).length, total: Math.round(Object.values(balances).reduce((s, x) => s + x * 100, 0)) / 100, balances, years, groups,
    wrongAccount: 91.15, typo: 9, cardStart: -50, cardEnd: (-5000 + red.reduce((s, x) => s + x.cents, 0)) / 100 };
  files["expected.json"] = JSON.stringify(expected, null, 1);
  return files;
}

/** The same household in English and in dollars, for the pictures of the guide. The formats of the bank files stay as they are. */
const ENGLISH = Object.entries({
  "Wohnen und Nebenkosten": "Housing", "Essen und Trinken": "Food", "Hausverwaltung Beispiel": "Example Property", "Versicherung Muster": "Sample Insurance", "Mobilfunk Beispiel": "Example Mobile", "Reinigung Express": "Express Cleaners",
  "Stadtwerke Musterstadt": "Sampletown Power", "Frischmarkt Muster": "Sample Market", "Buchversand Beispiel": "Example Books", "Apotheke am Platz": "Square Pharmacy", "Schuhhaus Zwei": "Second Shoes", "Blumen Beispiel": "Example Flowers",
  "Miete Wohnung 1": "Rent apartment 1", "Abschlag Strom": "Electricity", "Schlüsseldienst": "Locksmith", "Geschenkeladen": "Gift Shop", "Dienstleistungen": "Services", "Reinigungsmittel": "Cleaning supplies", "Monatsrechnung": "Monthly bill", "Warenrückgabe": "Returned goods",
  "Karte aufladen": "Card top-up", "Blaue Karte": "Blue card", "Rote Karte": "Red card", "Wald Depot": "Forest Broker", "Sonnen Broker": "Sunny Broker", "Muster GmbH": "Sample Inc.", "Max Muster": "Sam Sample", Girokonto: "Checking", Geldautomat: "ATM", Auszahlung: "Withdrawal",
  Einzahlung: "Deposit", Kreditkarte: "Credit card", Sparplan: "Savings plan", Umbuchung: "Transfer", Erstattungen: "Refunds", Geldanlage: "Investments", Einkommen: "Income", Unterhaltung: "Entertainment", Gesundheit: "Health", Medikamente: "Medicine",
  Versicherung: "Insurance", Lebensmittel: "Groceries", Kraftstoff: "Fuel", Getränke: "Drinks", Geschenke: "Gifts", Haushalt: "Household", Kleidung: "Clothes", Mobilfunk: "Mobile phone", Rechnung: "Bill", Gutschrift: "Refund", Rückgabe: "Return", Beitrag: "Premium",
  Schuhe: "Shoes", Bücher: "Books", Reisen: "Travel", Gehalt: "Salary", Zinsen: "Interest", Strom: "Electricity", Miete: "Rent", Hobbys: "Hobbies", hobbys: "hobbies", Fonds: "Funds", Auto: "Car", Kino: "Movies", Brot: "Bread", Karte: "Card",
}).sort((a, b) => b[0].length - a[0].length);
export const english = text => ENGLISH.reduce((t, [from, to]) => t.replaceAll(from, to), text);
export function writeEnglish(folder) {
  mkdirSync(folder, { recursive: true });
  const all = sample();
  for (const name of ["AndroMoney - sample.csv", "Musterbank_2025.csv", "Musterbank_2026.csv"]) {
    const lines = all[name].split("\n"), head = name.startsWith("Andro") ? 2 : 1;
    let text = [...lines.slice(0, head), english(lines.slice(head).join("\n"))].join("\n");
    if (name.startsWith("Andro")) text = text.replace(/^(\d+),EUR,/gm, "$1,USD,");
    writeFileSync(`${folder}/${name}`, text);
  }
  writeFileSync(folder + "/groups.json", english(JSON.stringify(JSON.parse(all["expected.json"]).groups)));
}

export function writeSample(folder) { mkdirSync(folder, { recursive: true }); for (const [name, text] of Object.entries(sample())) writeFileSync(`${folder}/${name}`, text); }
if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) { writeSample(process.argv[2] ?? "tests/out/sample"); }
