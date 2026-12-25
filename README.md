# MoneyApp Desktop

A Windows app for your household finances: reports, editing, and comparison with your bank's exports. It shares one encrypted file with [Money](https://github.com/holkwen/moneyapp), the app for the phone, and also works without it.

![Overview](docs/1-overview.png)

- **No account, no server, no tracking.** Your data is in one file, encrypted with your password (AES-256-GCM, PBKDF2). Keep it in a folder that Google Drive or another service syncs, and phone and PC use the same data.
- **Finds mistakes.** The bank check compares your entries with exports from your bank: missing, entered twice, wrong amount, wrong account.
- **Investments.** Holdings, dividends, gains from your brokers' exports, and optional live price updates from your own API keys.
- **Several currencies.** Accounts in other currencies, cryptocurrencies or anything else you count, with transfers between them. Exchange rates are only what you type in.
- **Recurring payments** such as rent and salary, added when they are due, also on the last working day of the month, with a warning if they may bring an account below zero.
- **18 languages.** Automatically matches Windows (English, German, French, Spanish, Italian, Portuguese, Dutch, Polish, Ukrainian, Czech, Swedish, Danish, Norwegian, Finnish, Romanian, Hungarian, Greek, Turkish) and can be switched anytime from the toolbar.
- **Windows Hello**, if you like, before your data is opened.
- **Questions in plain language**, if you like, answered by a language model on your own PC ([LM Studio](https://lmstudio.ai) or [Strata](https://github.com/Niko1221/Strata)). Nothing is sent anywhere else.

**[Getting started](GUIDE.md)**: installing, the first file, and everyday use.

This is a hobby project, shared as it is, without any guarantee. It isn't a bank and can't move money. It is not connected to any of the companies whose files it reads.

## What it reads

| From | Files |
|---|---|
| Money (phone) | `money.moneyapp` |
| AndroMoney | CSV export. Its `.db` backups are encrypted and can't be read. |
| Banks and cards | CSV exports of any bank. The app guesses what the columns mean, shows you the result to check, and remembers it. Save an Excel file as CSV first. |
| Brokers | CSV transaction exports, if you have a rule for the broker; see [below](#adding-a-broker) |

Exports are only read, never changed. Recurring payments that are due are added to your file when you open it. Every change to your own file is saved at once, after a safety copy in `%LOCALAPPDATA%\MoneyAppDesktop\copies`.

## When it uses the internet

Never by itself. Two things are off until you set them up:

- **Ask**, category suggestions and **Ask the AI model** for the columns of a bank file send requests only to this PC (`127.0.0.1`, port 1234 for LM Studio or 47831 for Strata; choose the program, the port and Strata's API key under **Ask > Server…**). The key is saved in `assistant-key.bin` in the settings folder, encrypted by Windows for your user account. The model can only call the reading functions in `AssistantTools.cs`; they do all calculations, and numbers in an answer that they did not supply are marked. LM Studio or Strata may log conversations.
- **Update prices** appears only if you configure one or more personal API keys under **Investments > Price source…** (saved in `%LOCALAPPDATA%\MoneyAppDesktop\price-source.bin`, encrypted by Windows for your user account; you can also put the lines below into a `price-source.txt` there, which the app takes over and deletes). None is enabled by default. Supported providers are tried in order: **Finnhub + OpenFIGI** (`finnhub:<key>`, 60 req/min for US stocks, converted to your currency via free ECB rates from `api.frankfurter.dev`), **Twelve Data + OpenFIGI** (`twelvedata:<key>`, 800 req/day, auto-paced at 8/min), and **EODHD** (`eodhd:<key>|limit=20`, supports ISIN & European ETFs with a configurable daily call limit). Only the ISIN (or resolved ticker) and your personal API key are sent. Please check that your chosen source's terms allow personal use.

## Building it

You need Windows and the .NET 10 SDK; there are no other packages.

```
dotnet publish MoneyAppDesktop.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

`setup-windows.ps1` adds shortcuts and opens `.moneyapp` files with the app; `-Remove` undoes it. Tests: see [tests/README.md](tests/README.md). They use an invented household.

| Where | What |
|---|---|
| `Ledger.cs`, `CategoryBook.cs` | entries, totals, and what a category counts as: the group chosen for it decides, never its name |
| `BackupFile.cs`, `NewFile.cs`, `Hello.cs` | the encrypted file, a new one, the saved password. The format is described in the phone app's [FORMAT.md](https://github.com/holkwen/moneyapp/blob/main/FORMAT.md). |
| `Recurring.cs`, `RecurringWindow.cs` | recurring payments: their dates, what is due, and the window for them |
| `Outlook.cs` | balances after the known payments of the next days |
| `BankRule.cs` | how to read one bank's export: the rule, saved as JSON, and the code that follows it |
| `BankGuess.cs`, `BankRuleWindow.cs`, `BankRuleHelp.cs` | guessing the columns of an unknown file, the window to correct them, help from the language model |
| `BankCheck.cs`, `AddMissing.cs` | comparison with the bank |
| `BrokerRule.cs` | how to read one broker's export: the rule, written as JSON, and the code that follows it |
| `Brokers.cs`, `Trades.cs`, `Records.cs`, `Prices.cs` | holdings, typed trades, broker data in the file, prices |
| `Assistant.cs`, `AskServerWindow.cs`, `AssistantTools.cs`, `Suggestions.cs` | the language model |
| `MainWindow.*`, `Charts.cs`, `Theme.cs`, `AccountIcons.cs` | the window, its colours and pictures |
| `AboutWindow.cs` | version, folders and links |
| `Loc.cs`, `locales/*.json` | UI translations (18 languages) |

### Adding a bank

Open the bank's file in the app and check the columns. The app then saves a rule in `%LOCALAPPDATA%\MoneyAppDesktop\bank-rules`. It contains the names of the columns, but no bookings, so you can give it to others: they put it into the same folder. `BankRule.cs` explains every setting, also those without a field in the window, such as patterns that find the shop in a longer text; `tests/rules/banks` has examples.

### Adding a broker

Brokers name their transactions very differently, so the app can't guess them. Write a rule as a JSON file and put it into `%LOCALAPPDATA%\MoneyAppDesktop\broker-rules`. It says what the columns mean, and which words stand for a purchase, a dividend and so on. Start from an example in `tests/rules/brokers`; `BrokerRule.cs` explains every setting. An account in the app whose name contains the broker's name is linked to it. Lines the rule doesn't cover are counted as not understood, never guessed. Please compare the holdings with your broker before you rely on them.

License: [MIT](LICENSE)
