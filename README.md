<div align="center">
  <h1>📉 NexusFolio</h1>
  <h3>Real-Time Tracking for Stocks, Crypto and Commodities</h3>
  <p>A USD-based portfolio and market dashboard with a modern sidebar interface.</p>
</div>

---

## 🚀 About

**NexusFolio** is a desktop app that lets you follow your own portfolio and the
global markets from a single screen, in real time.

Everything is denominated in **US Dollars**. Borsa Istanbul stocks (THYAO, ASELS
and friends) are divided by the live `TRY=X` rate and shown in USD automatically,
so every position in the portfolio is comparable.

## ✨ Features

* 🧭 **Sidebar navigation** — move between Portfolio, Markets and Alerts without losing your place.
* 💼 **Your portfolio, starting from zero** — no demo data. You add your own transactions with purchase price, quantity and date.
* 🔢 **Fractional quantities** — 0.0025 BTC or 1.234567 fund units are entered as easily as 42 shares, with 8 decimal places of precision.
* 💵 **Enter a quantity or an amount** — type how much you spent and the quantity is worked out from the price.
* 💸 **Sell, in lira or dollars** — record a full or partial sale and the trade is kept, not deleted: what you sold, when, and what it actually made. Gold sold at a jeweller pays out in lira, so proceeds can be entered that way and are converted at the live rate.
* ✎ **Edit any transaction** — fix a mistyped quantity or price without deleting the row and losing its purchase date.
* 🧮 **Buy the same asset again and it reads as one holding** — a summary row shows total quantity, weighted average cost and combined profit; expand it to see what each individual purchase cost and when.
* 🔍 **Profit in detail** — open, realized and dividends totalled into one figure; profit split by category; how long each position has been held and what that is worth annualised.
* 📈 **Performance history** — a value-vs-invested chart over 1M / 3M / 1Y, rebuilt from your purchase dates and historical closes, so it is useful from the first day rather than only going forward.
* 📊 **Wide market coverage** — 986 assets, including most of Borsa Istanbul (621 companies), plus crypto, US stocks, mutual funds, ETFs, commodities, indices and forex.
* 🆕 **New listings** — companies that IPO on Borsa Istanbul are in the catalog, so a recent listing can be found by name instead of by memorising its ticker. `XHARZ.IS` tracks the BIST IPO index as a whole.
* ⚖️ **Gram gold and silver** — held by the gram as they are in Turkey, priced automatically from the ounce contracts. A 0.10 g holding reads as `0.1`, not `0.0032151`.
* 🏦 **Funds** — US mutual funds (VFIAX, FCNTX, VBTLX…) and Borsa Istanbul ETFs, priced live like anything else.
* ✏️ **Hand-priced assets** — Turkish TEFAS funds are not carried by any public price feed, so you can enter their price yourself and still get profit/loss. Those rows are never sent to the price service.
* 🛡️ **Symbol confirmation** — type a ticker by hand and the app tells you what it resolved to before saving. `TTE` is a TEFAS fund code *and* TotalEnergies; without this check you would silently get an oil company's price.
* ⭐ **Favorites** — star anything you want to watch. Starred assets persist and stay pinned to the top.
* 🔔 **Price alerts, both ways** — get told when an asset rises above *or* falls below the price you set.
* ⚡ **Stays responsive** — prices refresh every 10 seconds through batched, concurrent API requests. The window never freezes.

## 🔒 Where your data lives

Your portfolio is **not** stored inside this repository. It lives in your own
application folder:

```
%LOCALAPPDATA%\NexusFolio\portfolio.db
```

This is deliberate — holdings are personal data, and keeping them out of the
project folder means they cannot be committed by accident. See
[DATABASE.md](DATABASE.md) for the full map, including where an older `Test.db`
would be and how it gets migrated.

## 🛠 Built with

* **UI:** C#, WPF (.NET 9.0)
* **Storage:** SQLite with Dapper
* **Data source:** Yahoo Finance (bulk spark API and chart API)
* **Concurrency:** `Task.WhenAll` to fetch dozens of quotes in parallel
* **Tests:** xUnit — 208 tests

## 💻 Running it

```bash
dotnet run --project NexusFolio
```

Or double-click `Start.bat`, which builds first and falls back to the last
working build if the build fails.

## 🧪 Running the tests

```bash
dotnet test NexusFolio.Tests
```

Tests create their own database in a temporary folder and never touch your real
portfolio.
