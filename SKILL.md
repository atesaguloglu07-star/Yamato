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

* Run with `dotnet test NexusFolio.Tests` — 117 tests. The ones in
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
* Adding a new asset to `assets.json` means **verifying the symbol against the live
  endpoint first** — name, currency and instrument type. Never add one from memory.
  Watch the currency in particular: `CurrencyOf` derives it from the exchange
  suffix, and `.L` is assumed to be GBp (pence). A `.L` instrument quoted in whole
  GBP would render at 1/100th of its value.

### 5. UI and logic (`MainWindow.xaml.cs`)

* Views are `Grid`s toggled by `Visibility` from the sidebar buttons — an SPA-like
  structure in one window.
* A `DispatcherTimer` refreshes every **2 seconds**, asynchronously.
* Requests run concurrently via `Task.WhenAll`, not sequentially.
* The market list refreshes in rotation, a slice per pass, and only while its tab
  is open. Fetching hundreds of assets every pass would trip rate limits.
* Favorites are pinned with `.OrderByDescending(x => x.IsFavorite)`.
* Allocation chart colors come from `ChartPalette`, which is verified for contrast
  and color-vision separation. **Slot order is a safety mechanism, not decoration**
  — reordering slices by value breaks the adjacent-pair guarantee.

## 🚀 Terminal commands

| Task | Command |
| :--- | :--- |
| **Build** | `dotnet build` |
| **Run** | `dotnet run --project NexusFolio` |
| **Test** | `dotnet test NexusFolio.Tests` |
| **Inspect the database** | `python inspect_database.py` |
