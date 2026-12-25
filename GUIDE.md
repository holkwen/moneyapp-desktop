# Getting started

The pictures show invented data.

## Installing

1. Download a zip file from [Releases](https://github.com/holkwen/moneyapp-desktop/releases):
   - **`…-win-x64-standalone.zip`** — ready to run, nothing else to install.
   - **`…-win-x64.zip`** — smaller download; requires the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Unpack it into a folder of your own and start `MoneyAppDesktop.exe`.
3. Windows may warn about an unknown publisher, because the program is not signed. If you would rather not trust a download, you can build it yourself; see the [README](README.md#building-it).
4. Optional: `powershell -ExecutionPolicy Bypass -File setup-windows.ps1` in that folder adds shortcuts and opens `.moneyapp` files with the app. `-Remove` at the end undoes it.

## Your file

**If you already use Money on your phone,** click **Open…** and choose its `money.moneyapp`, for example in the folder of Google Drive for desktop.

**If you start from nothing,** click **New file…**:

![New file](docs/2-new.png)

Choose a password with at least 12 characters, and keep it in a password manager. **Nobody can recover it.** If you put the file into a folder that Google Drive syncs, your phone can open the same file later.

**If you come from AndroMoney,** import its CSV export on the phone first. The desktop app can show such an export, but not change it.

The app opens the last file by itself. With **Remember on this PC**, it doesn't ask for the password again. **Security…**, under the settings button at the top right, adds Windows Hello, so that opening needs your fingerprint, face or PIN.

## Every day

- **New entry…** (Ctrl+N) adds an expense, income or transfer. Double-click an entry under Transactions to change it, Ctrl+Z undoes.
- Accounts are on the **Overview** tab: **Add…** for a new one, **Correct balance…** if one is wrong.
- Under **Categories > Edit categories**, every category has a group that decides what it counts as. Refunds lower your expenses, investments are counted apart, and transfers between your own accounts count as neither.
- The app saves every change at once. If the phone changed the file meanwhile, the window shows it when you come back; F5 reads it again.
- **Language:** the app follows your Windows language automatically (18 European languages supported). Use the settings button at the top right to switch anytime.
- **Version:** **About** in the same menu shows which version you have, and where the program and its settings are.

### Recurring payments

Rent, salary, subscriptions or monthly savings need to be entered only once. Choose **Repeats** in the window for a new entry, or in an entry you already have.

- **How often:** weekly, monthly, yearly, or on the last working day of the month. **Interval** 3 with **Monthly** means every quarter.
- **On days off:** a payment planned for a weekend moves to the next or the previous working day, or keeps its date. In euros, bank holidays such as Good Friday count as days off, too.
- **Ask me first:** for amounts that vary, such as electricity. When such a payment is due, a button at the top opens the list, where you confirm it, change the amount, or skip it.
- **Credit card:** if your card collects its balance from your checking account every month, enter that once as a **Transfer** from the checking account to the card, choose when it **Repeats**, and tick **Pay all that is owed**. The app then works out the amount from the card's balance, warns you if the checking account may not have enough, and lets you confirm the amount when it is due. What you still buy with the card until then is added as you enter it.
- **Transactions > Recurring…** lists them all, and what comes in the next 31 days. It also shows each account's balance after every payment, and the lowest one, to help you keep enough money on it. On the same day, expenses count before income. Everyday spending is not included, so leave a margin. If an account may fall below zero, a button at the top says so. There you can change, pause or delete them. The **Overview** tab shows what all accounts together should have at the end of the month; point at it to see each account. Past entries stay as they are.

The phone and the PC share the list. Whichever is opened first adds what is due, also what was missed meanwhile, and nothing is added twice. So opening your file can save new entries in it, after a safety copy. Recurring payments work with accounts in your main currency.

Update the app on **all** your devices, including the phone, before you set up the first one, and again before you first use **Pay all that is owed**: older versions can't open the file after that, and say so.

### Several currencies

The file has one main currency, which reports and totals use. Each further account can have its own: choose it under **Add…**, or **Other currency…** for anything else, with a short code of your own. Give the exchange rate once; an account keeps its currency.

- **Transfers** between currencies: enter what you sent, then either what arrived or the rate. The other one is worked out. The button **1 EUR =** turns the rate round.
- **Expenses and income** are entered in the account's currency. The app suggests your last rate, which you can change.
- Every entry keeps the rate it was made with, so past months never change. Balances use your newest rate; **Rates…** on the **Overview** tab updates it.
- The bank check compares in the account's own currency.

Update the app on **all** your devices, including the phone, before you add the first account in another currency: older versions can't open the file after that, and say so.

## Comparing with the bank

![Bank check](docs/3-bank.png)

1. Download the transactions as CSV in your online banking.
2. Open the **Bank check** tab and the file. You can open files of several accounts; the app finds out which is which, or asks if it can't tell.
3. The list shows only what differs. **Correct…** fills in the bank's values, **Add missing…** enters what you forgot after you confirm it, and **Mark as OK** hides what is fine as it is.

**If the app doesn't know your bank yet,** it guesses what the columns in the file mean and shows you the bookings it would read:

![Columns of an unknown file](docs/4-columns.png)

Check the account, some dates, and that payments are negative. If something is wrong, choose another column. You do this once for each bank. **Columns…** on the **Bank check** tab opens this window again later.

Work from top to bottom until the difference at the top is zero, or the same as before the first day in the file. **Correct balance…** removes an old difference that you can't explain.

## Investments

The app needs a rule for each broker; the [README](README.md#adding-a-broker) explains how to write one. Then open the transaction exports of your brokers on the **Investments** tab. **Save in my file…** moves them into your encrypted file, so the phone shows them, too. **New trade…** enters a purchase or sale that is not in an export yet; a later export replaces it.

### Updating prices

Live price fetching is off by default. To enable it, click **Price source…** on the **Investments** tab and enter one or more personal API keys (the dialog includes direct links to each provider's signup page):

- **Finnhub** (free: 60 calls/min) — fast US stock prices, automatically converted to your file's currency using ECB rates.
- **Twelve Data** (free: 800 calls/day, 8/min) — US stocks and some global exchanges, auto-paced by the app.
- **EODHD** (free: 20 calls/day) — resolves ISINs directly, including European stocks, UCITS ETFs, ETCs, and mutual funds. You can set an in-app **Daily limit** (default `20`) so the app stops before exceeding your free quota.

When multiple providers are configured, they are tried in order and only securities not found by an earlier provider fall through to the next. For a mixed US and European portfolio, configuring **Finnhub + EODHD (limit 20)** lets Finnhub update US stocks in seconds while reserving EODHD calls for European ETFs, funds, and stocks.

- Click **Update prices** to refresh all holdings, or select specific rows in the table and click **Update N selected** to refresh only those.
- The **Updated** and **Source** columns show when each holding's price was last refreshed and which provider supplied it.

## Asking questions

The **Ask** tab answers questions about your entries with a language model on your own PC. It is off until you turn it on.

- **LM Studio:** load a model and turn on the server in its Developer section.
- **Strata:** load a model, and create or copy the API key on its **Serving** page. In MoneyApp, click **Server…** on the **Ask** tab, choose Strata and enter the key.

## If something goes wrong

- **Safety copies** from before each change are in `%LOCALAPPDATA%\MoneyAppDesktop\copies`. They open with your password.
- **Problems** can be reported under [Issues](https://github.com/holkwen/moneyapp-desktop/issues). Please never attach your file, bank exports or pictures with real amounts. For a bank file that isn't read correctly, the line with the column names and one invented line are enough.
