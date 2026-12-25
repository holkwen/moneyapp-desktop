# Tests

`node tests/run.mjs` runs everything in about two minutes. It needs Windows, the .NET 10 SDK, Node.js, Git for Windows (its openssl), Microsoft Edge, and the [phone app's repository](https://github.com/holkwen/moneyapp) next to this one, in a folder named `MoneyApp`. Some tests expect German regional settings.

`sample.mjs` writes an invented household: three years of entries, and matching exports of a bank, two cards and two brokers, with known mistakes. The banks and brokers and their formats are invented, too; `rules` tells the app how to read them. Only the ISINs and names of securities are real. `expected.json` has the totals, added up separately from the apps. The data ends on 19 December 2026.

A message box that nobody can answer ends a test and is reported with its text (`desktop/MessageBoxes.cs`).

Nothing touches your own file or settings: every test gets throwaway files in `tests/out` and its own settings folder through `MONEYAPP_DESKTOP_SETTINGS`.

- `desktop/`: `harness` import and charts, `newt` starting without data, `curt` accounts in several currencies (its file goes on to the phone's code and back), `recurt` recurring payments (the same, and the dates and balances against the phone app's `recurring-cases.json` and `outlook-cases.json`), `guidet` currency formats and guide pictures, `loct` UI localization across all 18 European languages and the About window, `bankt` bank check, `visat` cards, `rulet` files of unknown banks, `editt` editing, `catt` categories, `hellot` Windows Hello with a made-up key, as nobody can confirm in a test, `askt` the Ask tab with a made-up LM Studio and Strata, `invt` broker exports, `pricet` prices (made-up answers, no internet), `tradet` typed trades, `rect` broker data in the file
- `phone/`: the phone app in a headless browser; `start-ui` is someone new without data and makes the pictures for the phone app's guide; `i18n-ui` checks UI localization across all 18 languages; `recur-ui` lets months pass with recurring payments; `tabs-ui` uses the app in two tabs at once; `parity` compares its holdings with the desktop app's; `new-file` reads a file made on the PC

Please never add real exports to this repository, not even shortened ones.
