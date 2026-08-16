<div align="center">
  <h1>🛠️ NexusFolio Development Guide (SKILL)</h1>
  <h3>Working notes for developers and AI agents</h3>
</div>

---

## 🎯 Purpose

This file explains the architecture and the decisions behind it, for anyone —
human or agent — working on the project. The app is organised around a sidebar
with three views: Portfolio, Markets and Alerts.

## 🏗️ Architecture and design decisions

### 1. Models

* **`PortfolioItem.cs`** — an asset in your wallet (the `Portfolio` table). Profit
  and loss are computed here, in USD.
* **`MarketItem.cs`** — a row on the Markets screen. Implements
  `INotifyPropertyChanged`; the `IsFavorite` flag drives the star toggling live in
  the UI.
* **`PriceFormat.cs`** — formatting. Pinned to the invariant culture so the app
  never renders "96.000,00" inside an English interface, and so the values are
  identical on every machine.
* **`NumberInput.cs`** — parsing. Accepts both "0.0025" and "0,0025", because
  people paste values from exchanges and spreadsheets. A plain `decimal.Parse`
  under a Turkish culture reads "0.0025" as 25 — that is the bug this prevents.

### 2. Database and ORM (`Services/DatabaseService.cs`)

* **SQLite**, stored at `%LOCALAPPDATA%\NexusFolio\portfolio.db` — **not in the
  project folder.** A portfolio is personal data; keeping it out of the repo means
  it cannot be committed by accident. A legacy `Test.db` is copied once to the new
  location on first run. Full map in [DATABASE.md](DATABASE.md).
* Tables:
  * `Portfolio` — the assets you hold. Starts empty; there is no demo data.
  * `Favorites` — symbols starred on the Markets screen.
  * `Alarms` — target price alerts.
* **`Quantity` is decimal, not an integer**: 0.0025 BTC or 1.234567 fund units are
  valid, to 8 decimal places. New databases declare the column `DECIMAL`; older
  `INTEGER` columns still store fractions correctly thanks to SQLite's dynamic
  typing, so the table is never rebuilt.
* **`IsManualPrice` / `ManualPrice`** cover assets no price feed carries. Turkish
  TEFAS funds are not on Yahoo and TEFAS blocks automated access, so the user
  supplies the price. `CollectSymbolsToRefresh` filters these rows out entirely —
  which also removes any chance of a fund code matching an unrelated ticker.
* Schema upgrades check `pragma_table_info` first. **Never wrap an ALTER in an
  empty `catch`**: SQLite refuses a non-constant default such as
  `CURRENT_TIMESTAMP` on a column added later, and a silently swallowed failure
  crashes the app on the next query.
* **Dapper** for querying (`Query`/`Execute`).

### 3. Tests (`NexusFolio.Tests`)

* Run with `dotnet test NexusFolio.Tests` — 208 tests. The ones in
  `SymbolLookupTests` reach the network; they stay quiet rather than fail when
  there is no connection, but assert strictly when the service answers.
* Every test builds its own database in a temporary folder and never touches the
  user's real portfolio. That is why `DatabaseService` and `AssetCatalogService`
  each have a second constructor taking an explicit path.
* `AssetSearch` keeps Turkish character folding on purpose. It is about keyboard
  input, not interface language: many catalog entries are Turkish companies and
  people type them unaccented, so "sisecam" has to find "Şişecam".

### 4. Market data (`Services/MarketDataService.cs`)

* **Currency conversion:** everything is shown in **USD**. Borsa Istanbul symbols
  (ending in `.IS`) are converted with the live `TRY=X` rate, cached for 5 minutes.
* **Bulk fetching:** one request per symbol gets rate-limited by Yahoo almost
  immediately (HTTP 429). All symbols are collected and fetched in batches from
  the `spark?symbols=` endpoint instead.
* Index points and currency pairs are never converted — they are not monetary
  amounts, and dividing them by a rate produces nonsense.
* **`LookupSymbolAsync` before trusting a hand-typed ticker.** A wrong match is
  silent: `TTE` is a TEFAS fund code, but Yahoo resolves it to TotalEnergies SE.
  The dialog shows the resolved name, currency and instrument type so the mismatch
  is visible before anything is saved.
* **Derived assets** (`source` + `divisor` in `assets.json`) are priced from another
  symbol in a different unit. `XAU-GRAM` is `GC=F` divided by 31.1034768, because
  gold is quoted per troy ounce but held by the gram in Turkey. Storing grams as a
  fraction of an ounce would be correct and unusable — 0.10 g reads as 0.0032151.
  Both `MarketDataService` and `PortfolioHistoryService` have to know about these,
  or the chart reports no history for them.
* **How the Borsa Istanbul list was built.** Ticker codes were scraped from KAP,
  Wikipedia and halkarz.com (1,491 candidates), then filtered through the bulk
  `spark` endpoint — it simply omits symbols it does not know, which makes it a
  reliable existence check. 672 survived; official names came from the JSON embedded
  in KAP's company page. Nothing entered the catalog on the strength of a scrape
  alone. Note `isyatirim` and the Borsa Istanbul JSON endpoints both refuse
  unauthenticated requests (401/404), and Yahoo's `v7/quote` needs a crumb (401).
* Turkish lowercasing maps `I` to `ı`, which is correct for Turkish words
  ("YATIRIM" → "Yatırım") and wrong for foreign ones ("CARRIER" → "Carrıer").
  Four names needed fixing by hand; check for it when regenerating.
* Adding a new asset to `assets.json` means **verifying the symbol against the live
  endpoint first** — name, currency and instrument type. Never add one from memory.
  Watch the currency in particular: `CurrencyOf` derives it from the exchange
  suffix, and `.L` is assumed to be GBp (pence). A `.L` instrument quoted in whole
  GBP would render at 1/100th of its value.

### 5. UI and logic (`MainWindow.xaml.cs`)

* Views are `Grid`s toggled by `Visibility` from the sidebar buttons — an SPA-like
  structure in one window.
* A `DispatcherTimer` refreshes every **10 seconds**, asynchronously. The market list
  goes every second pass, so it lands on 20. These are one constant and one multiplier
  at the top of the file — quote the code, not a remembered number, when changing them.
* Requests run concurrently via `Task.WhenAll`, not sequentially.
* The market list refreshes in rotation, a slice per pass, and only while its tab
  is open. Fetching hundreds of assets every pass would trip rate limits.
* Favorites are pinned with `.OrderByDescending(x => x.IsFavorite)`.
* Allocation chart colors come from `ChartPalette`, which is verified for contrast
  and color-vision separation. **Slot order is a safety mechanism, not decoration**
  — reordering slices by value breaks the adjacent-pair guarantee.

### 6. Performance history (`Services/PortfolioHistoryService.cs`)

* The app stores **no historical snapshots**. The chart is reconstructed instead
  from each position's purchase date plus historical closes, so it is useful
  immediately rather than only from the day the feature shipped.
* The network fetching and the arithmetic are deliberately separate.
  `PortfolioSeriesBuilder` is pure and carries the awkward rules, which is what
  makes them testable without a live service:
  * A position contributes nothing before its purchase date.
  * Calendars differ — stocks trade ~252 days a year, crypto 365, and FX rates
    publish on their own schedule. A missing day never means "worth nothing"; the
    last known price is carried forward.
  * FX rates are carried forward too. In practice only 3 of 5 recent days had a
    matching rate date, so an exact join would riddle the chart with holes.
  * Days before any rate is known are **dropped**, not converted at a guessed rate.
  * Hand-priced assets are held flat, and the user is told so in the status line.
* History is fetched on demand and cached for 30 minutes — it is off the live
  refresh loop, since yesterday's closes do not change.

### 7. Selling and editing

* **Selling is not deleting.** `SellPortfolioItem` records the trade in `Sales` and
  reduces the position **in a single transaction** — doing one without the other
  leaves the portfolio wrong in a way nobody notices for weeks. Selling the whole
  position removes its row; the record lives on in `Sales`.
* Proceeds can be entered in lira. `TRY=X` is therefore fetched on **every** refresh,
  not only when a lira-denominated asset is held: a portfolio of dollar-quoted assets
  would otherwise never look up the rate, and selling gold in lira — the normal case
  in Turkey — would be silently unavailable.
* Editing keeps the row id and its purchase date. The old workaround (delete and
  re-add) destroyed the date the performance chart is rebuilt from.
* **`UndoSale` reverses both halves** — it removes the record *and* returns the units.
  Deleting the record alone would leave them missing and the portfolio understated.
  The lot is found by `Sales.PortfolioId`, **not** by matching on price:
  Microsoft.Data.Sqlite binds decimals as TEXT while the column is REAL, so
  `AveragePrice = @BuyPrice` never matched and undo silently created a duplicate row.
* The sell dialog refills the proceeds whenever the quantity changes, unless the user
  typed their own amount. Without that, reducing the quantity kept the total from the
  previous one — selling 1 of 3.96 grams booked a 281% gain that never happened. It
  also warns when the implied unit price is more than 50% away from the market.

### 8. Sold positions in history

* The performance chart is built from open positions **and** closed trades. Using
  open positions alone rewrites the past: sell an asset held for six months and
  those six months redraw as though it was never owned.
* A sold lot is priced as a holding up to its sale date, and counts as **cash**
  afterwards. That also stops the line cratering on the day of a sale, when nothing
  was actually lost. Its cost basis stays in the invested line permanently.

> **Change notification is not optional here.** `Quantity`, `AveragePrice`,
> `CompanyName`, `PurchaseDate` and `DividendIncome` all raise `PropertyChanged`,
> because a sale or an edit alters them while the row is on screen. They were plain
> auto-properties once: selling 2 of 3.96 grams updated the database correctly but
> the table kept showing 3.96 until restart. Every data-layer test passed — only
> running the app caught it.

### 9. Several purchases of one asset

* Buying gold twice writes two rows — each keeps its own date and price, and that
  record is the point of the app. `PositionGroup` sits on top: total quantity,
  **weighted** average cost, combined profit. Averaging the two prices instead
  would be wrong whenever the amounts differ.
* The table groups on `PortfolioItem.Group`, and `GroupFor` returns the **same
  instance** per symbol every refresh. A fresh instance each tick would make the
  grouped table collapse and redraw twice a second.
* Annualised return is withheld under a week. Scaling two days of movement to a
  year produces spectacular figures that mean nothing.
* `CategoryPerformance.Build` puts unknown symbols under "Other" rather than
  dropping them, so the parts always add up to the whole.
* The Performance summary shows **value against cost**, not value now against value
  at the start of the window. Comparing the ends of the line counts money paid in
  during the period as if it were profit — adding a second gold purchase mid-period
  displayed "+104%" when the holdings had barely moved.
* The portfolio screen is a `ScrollViewer`. With summary cards, allocation and the
  table stacked it is taller than a laptop screen, and the table was previously
  pushed off the bottom where it could not be reached at all.

## 🚀 Terminal commands

| Task | Command |
| :--- | :--- |
| **Build** | `dotnet build` |
| **Run** | `dotnet run --project NexusFolio` |
| **Test** | `dotnet test NexusFolio.Tests` |
| **Inspect the database** | `python inspect_database.py` |
