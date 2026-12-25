// What the browser tests share: using the page like a person, who waits until a button is there and the app has reacted.
export const SLOW = process.env.CI ? 3 : 1; // GitHub's machines are much slower; this only makes the tests give up later
const sleep = ms => new Promise(r => setTimeout(r, ms));
const until = async f => { for (const end = Date.now() + 10_000 * SLOW; Date.now() < end; await sleep(50)) if (await f()) return true; return false; };

/** js runs an expression in the page. */
export const actions = js => ({
  click: async t => {
    const slow = t === "Open" || t === "Set password"; // the key takes a while; then there is a message or the next view
    if (slow) await js("document.querySelector('#toast').replaceChildren()");
    if (!await until(() => js(`(()=>{const b=[...document.querySelectorAll('nav button'),...document.querySelectorAll('#view button, #toast button, #update button')].find(b=>b.innerText.trim().replace(/\\d+\\+?$/,'').trim()===${JSON.stringify(t)})??[...document.querySelectorAll('#view button, #update button')].find(b=>b.innerText.trim().startsWith(${JSON.stringify(t)}));if(!b||b.disabled)return false;b.click();return true})()`))) throw new Error("no button " + t);
    if (slow) await until(() => js(`!!document.querySelector('#toast').innerText || ${t === "Open"} && !document.querySelector('#open-password')`));
    // these end in another view; clicking on before that would be undone by it
    if (/^(Restore this backup|Merge into this app|Use this file's password)$/.test(t)) await until(() => js(`![...document.querySelectorAll('#view button')].some(b => b.innerText.trim() === ${JSON.stringify(t)})`));
    await sleep(250);
  },
  type: async (sel, v) => {
    if (!await until(() => js(`!!document.querySelector(${JSON.stringify(sel)})`))) throw new Error("no field " + sel);
    await js(`(()=>{const i=document.querySelector(${JSON.stringify(sel)});i.value=${JSON.stringify(v)};i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}))})()`);
  },
});
