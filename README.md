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
* 👛 **A wallet, not a spreadsheet** — the balance sits on a card of its own with the lira equivalent, today's move and what you put in against what has come of it.
* 🖥️ **A board across the top** — one chip per holding in value order, with its worth, its direction and its share of the portfolio: the dealing-room read of "what is happening to my money right now", before any scrolling.
* 💰 **What each investment made you** — expand a position and it says it in a sentence: *you put in $ 1,240.00, it is worth $ 1,512.30 — made $ 272.30 (+21.96%)*. Underneath, the three kinds of money that get added into "profit" are kept apart: still on paper, already banked, and dividends paid out.
* 🧭 **Where you started against where you are** — *started with $ 22.97 · you added $ 64.68 · balance now $ 86.87 · earned −$ 0.77*. Paying money in raises the balance without earning anything, so it is subtracted before the profit is worked out — and shown in its own column, so the subtraction is visible rather than something you have to take on trust.
* 🥇 **Earnings by asset** — every asset ranked by what it actually earned, held and sold alike. Sell a holding in full and it leaves the portfolio table entirely, so without this the asset that made you the most could be the one nothing on screen mentions.
* 🧾 **Commission counted** — enter what the broker charged and it becomes part of the cost, so profit is measured after fees rather than before them. On a small position a 0.2% commission is more than a day's movement; left out, every figure in the app reads better than the account does.
* 💱 **Asset or exchange rate?** — a Borsa Istanbul share can be up 30% in lira and down in dollars over the same weeks. This splits each foreign holding's return into the part the asset produced and the part the rate did to it, from the rate on the day you bought.
* 🔥 **After inflation** — enter an annual rate and Performance also shows what your money can *buy*, not just what the balance says: what you put in, what it would need to be worth today just to have kept pace, and what you actually have.
* 📐 **Compare with gold, BIST 100, S&P 500 or Bitcoin** — a second line showing what the same money, paid in on the same days, would be worth in something else instead.
* 🎯 **Target allocation** — name the share you mean to hold in each category and the app says how far you have drifted and what the gap is worth in money. Portfolios drift by doing nothing at all.
* 🧮 **Realized gains by year** — what was actually banked in each calendar year, split by kind of asset. Figures only; no tax rate is applied.
* 💵 **Dividends found for you** — "Check dividends" looks up what your holdings should have paid since you bought them and offers to record it. Nothing is written without your say-so.
* 🔔 **Alerts that do not interrupt** — a notice in the corner and a flashing taskbar button instead of a modal dialog, so an alert that fires while you are typing somewhere else neither steals the keyboard nor freezes the app. Set them as a price or as "5% below where it is now".
* 📉 **Any asset's price history** — double-click a row in Markets for its 1M / 3M / 1Y chart, with the high, the low and what it did over the range.
* 📝 **Why you bought it** — a note kept against the position and carried onto the trade when you sell. Six months on, a position down 20% is either a thesis playing out slowly or a mistake, and the numbers cannot tell those apart.
* 💾 **Backed up without being asked** — a copy of the database is taken the first time the app opens each day, the last 7 are kept, and restoring one sets the current file aside first. Plus CSV export for Excel, an accountant, or checking against a broker statement.
* 🔢 **Fractional quantities** — 0.0025 BTC or 1.234567 fund units are entered as easily as 42 shares, with 8 decimal places of precision.
* 💵 **Enter a quantity or an amount** — type how much you spent and the quantity is worked out from the price.
* 💸 **Sell, in lira or dollars** — record a full or partial sale and the trade is kept, not deleted: what you sold, when, and what it actually made. Gold sold at a jeweller pays out in lira, so proceeds can be entered that way and are converted at the live rate.
* ✎ **Edit any transaction** — fix a mistyped quantity or price without deleting the row and losing its purchase date.
* 🧮 **Buy the same asset again and it reads as one holding** — a summary row shows total quantity, weighted average cost and combined profit; expand it to see what each individual purchase cost and when.
* 🔍 **Profit in detail** — open, realized and dividends totalled into one figure; profit split by category; how long each position has been held and what that is worth annualised.
* 📈 **Performance history** — a value-vs-invested chart over 1M / 3M / 1Y, rebuilt from your purchase dates and historical closes, so it is useful from the first day rather than only going forward.
* 📊 **Wide market coverage** — 988 assets, including most of Borsa Istanbul (621 companies), plus crypto, US stocks, mutual funds, ETFs, commodities, indices and forex.
* 🆕 **New listings** — companies that IPO on Borsa Istanbul are in the catalog, so a recent listing can be found by name instead of by memorising its ticker. `XHARZ.IS` tracks the BIST IPO index as a whole.
* ⚖️ **Gram gold and silver** — held by the gram as they are in Turkey, priced automatically from the ounce contracts. A 0.10 g holding reads as `0.1`, not `0.0032151`.
* 🏦 **Funds** — US mutual funds (VFIAX, FCNTX, VBTLX…) and Borsa Istanbul ETFs, priced live like anything else.
* ⏱ **You are told how old a price is** — crypto, US shares and the exchange rate arrive live, but Yahoo publishes Borsa Istanbul about half an hour late and gold futures about ten minutes late. Anything meaningfully behind says so on its row, so a figure that disagrees with your broker's screen explains itself instead of looking like a bug.
* ❗ **Assets with no price feed are marked, everywhere** — anything the price service cannot value wears an amber **!** on the market list, on its position, on its board chip and in the earnings breakdown, with the money involved spelled out and a count that follows you into the sidebar. On the market list this is kept apart from "its turn in the rotation has not come round yet", which looks identical and means the opposite.
* ✏️ **Hand-priced assets** — Turkish TEFAS funds are not carried by any public price feed, so you can enter their price yourself and still get profit/loss. Those rows are never sent to the price service, and they carry a quiet `✎ hand-priced` chip so it is clear which figures move on their own and which are as old as the last time you typed them.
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

Daily backups sit beside it in `%LOCALAPPDATA%\NexusFolio\backups\`. Everything
else in this app can be fetched again; a year of hand-typed transactions cannot.

## 🛠 Built with

* **UI:** C#, WPF (.NET 9.0)
* **Storage:** SQLite with Dapper
* **Data source:** Yahoo Finance (bulk spark API and chart API)
* **Concurrency:** `Task.WhenAll` to fetch dozens of quotes in parallel
* **Tests:** xUnit — 468 tests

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
