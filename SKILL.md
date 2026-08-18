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
  the UI, and `IsPriceUnavailable` / `IsAwaitingPrice` keep "there is no feed for
  this" apart from "its turn has not come round yet" (see §10).
* **`AssetContribution.cs`** — what one asset earned, from open positions and
  closed trades together. Built fresh each refresh rather than stored; see §11.
* **`BalanceJourney.cs`** — where the balance started against where it is, with
  money paid in subtracted out of the profit; see §13.
* **`CurrencyEffect.cs`** — a foreign holding's return split into asset and
  exchange rate; see §15.
* **`RealReturn.cs`** — balance against purchasing power; see §15.
* **`TaxYearSummary.cs`** — realized gains grouped into calendar years.
* **`DividendEstimate.cs`** — what the payment history says a holding was owed; §16.
* **`AllocationTarget.cs`** — intended shares against actual ones; §18.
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
  * `Sales` — closed trades, kept so history stays truthful (§7, §8).
  * `Settings` — key/value preferences that belong to the portfolio (§18).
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

* Run with `dotnet test NexusFolio.Tests` — 468 tests. The ones in
  `SymbolLookupTests` reach the network; they stay quiet rather than fail when
  there is no connection, but assert strictly when the service answers.
* `TestCulture` pins the run to **en-US**, the culture `App.OnStartup` pins the
  running app to. The test host does not do this on its own, so it inherits the
  machine's regional settings and every assertion on a formatted figure passed or
  failed depending on whose laptop it ran on. `PriceFormat` is invariant, but the
  raw `:N2` interpolations scattered through the display helpers are not.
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
* **Not every market is quoted live, and the app has to say so.** Measured against
  the live endpoint on a weekday afternoon:

  | | delay |
  | :--- | :--- |
  | Crypto (`BTC-USD`, `ETH-USD`) | 0 min |
  | US equities (`AAPL`, `MSFT`) | 0 min |
  | FX (`TRY=X`) | 0 min |
  | Futures (`GC=F`, so gram gold and silver) | ~10 min |
  | **Borsa Istanbul (`.IS`)** | **~36 min** |

  This is Yahoo's delay, not a defect here — both the bulk and single endpoints
  return the same figure. But a broker's screen shows BIST in real time, so the
  two disagree and the app looks wrong. `Quote.MarketTime` records when the price
  actually traded (`regularMarketTime` from the chart endpoint, the matching
  `timestamp` entry from spark) and `DelayMinutes` is surfaced on the position
  row, the market list and the sidebar.
* `MarketTime` is read from the **index matching the last non-null close**, not the
  end of the timestamp array: the final buckets are often empty and would date a
  price to a minute it did not trade in. When the price falls back to
  `previousClose` the traded time is cleared, because the figure is yesterday's.
* A derived asset inherits its source's `MarketTime` — gram gold is exactly as
  fresh as the ounce contract it is divided from.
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
* **One copy at a time**, held by a `Local\` named mutex claimed in `App.OnStartup`
  before the database is opened. Two copies share one SQLite file: a restore swaps
  it out from under the other, both take a daily backup, and a setting saved in one
  is overwritten by the other's stale value on its next write — none of which
  announces itself. A second launch raises the existing window instead
  (`SW_RESTORE` first, or `SetForegroundWindow` on a minimised window merely
  flashes its taskbar button and the launch appears to do nothing).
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

### 10. Assets no price feed carries

* **`MarketDataService` decides this, nothing else infers it.** After a pass in
  which *every batch came back*, each requested symbol that produced no price is
  recorded in `_unavailable`; `IsUnavailable` is the single answer the screens ask.
  The `failedBatches == 0` guard is the whole point: a symbol sitting in a batch
  that failed was never really asked, and marking it "not carried" would hang a
  warning on a holding whose price is fine and arrives next pass.
* **This is not the same as "not fetched yet".** The market list is priced in
  rotation, a slice per pass out of nearly a thousand, so an empty price cell means
  either state — and they look identical while meaning the opposite. `MarketItem`
  keeps them apart as `IsPriceUnavailable` and `IsAwaitingPrice`; the first shows
  "no feed" in amber with a **!**, the second stays a muted dash.
* The badge is a filled amber disc (`AlertBadge`), not an outlined ⚠ glyph. It has
  to be findable by scanning a column of forty rows rather than by reading them.
  It appears on the market list, the position summary, each affected purchase, the
  board chip, the earnings breakdown and the sidebar — and the sidebar is the one
  that matters most, because a holding missing from every total in the app should
  not be discoverable only by returning to the one screen that mentions it.
* Hand-priced rows are **never** given the amber **!**: a price was entered on
  purpose, so nothing is missing from the totals. That is `NeedsManualPrice`, not
  `IsPriceUnavailable`.
* They do carry a quiet `✎ hand-priced` chip on the position summary and the board
  chip, because they are the *other* half of "no feed carries this asset" — the
  figure is only as current as the last time somebody typed it, and that was
  previously said only on the purchase row, which is collapsed by default. Two
  states, two markers: amber **!** means *act on this*, grey ✎ means *know this*.
* `HasDailyChange` is why those rows show "—" rather than "+$ 0.00" for today: a
  hand-priced lot has no previous close, so there is nothing to compare against.

### 11. What an investment earned

* `PositionGroup` carries the banked profit for its symbol as well as the open one.
  "What has this investment made me" is one question, and answering the open half
  on the portfolio screen and the banked half in a sales list further down is not
  an answer to it.
* The expanded position keeps the three kinds of money apart — **on paper**,
  **banked**, **dividends** — and only then adds them into "all in, earned". One
  number labelled "earned" hides the difference between a price that could give it
  all back tomorrow and cash already in hand.
* `AssetContribution` builds the Performance list from open positions **and**
  closed trades. Sell a holding in full and it leaves the portfolio table entirely,
  so without this the asset that produced the year's largest profit could be the
  one asset nothing on screen mentions. Its percentage measures against
  `OpenCost + RealizedCost`: selling removes the sold units' cost from the open
  position, and measuring the combined profit against what is left reports a gain
  against a fraction of the money that actually went in.
* Unpriced lots stay out of both sides. Valuing one at zero reports its whole cost
  as a loss — a claim about the market, when the only thing that happened is a
  missing feed.
* `HasDailyChange` needs a lot with a real previous close, not merely a non-zero
  previous value. Lots without one fall back to their current price, so a
  hand-priced holding would otherwise report a confident "today +$ 0.00" while its
  own row in the table says "—".

### 12. The board strip

* One chip per asset along the top of the Portfolio screen, bound to the same
  `PositionGroup` instances the table groups on — both update from one refresh.
* **Re-ordered only when the set of assets changes**, not on every pass. Sorting by
  value each tick would have two holdings of similar size swap places the moment a
  price moved, and a strip that rearranges itself under the pointer is harder to
  read than one in a slightly stale order. The figures stay live regardless:
  `PositionGroup` raises its own change notifications.

### 13. Started with, have now

* `BalanceJourney` answers "I opened with X and I have Y — how much did I earn?"
  The naive answer, `Y − X`, stops being true the moment any money is paid in:
  adding $500 raises the balance by $500 without a holding having moved. For a
  portfolio being funded regularly that is most of the number.
* `StartedWith` is the **first day's** total, not the first row entered — several
  orders on the opening day are one act of funding it, and recording an older
  transaction later moves where the story starts. `AddedSince` is
  `TotalIn − StartedWith`, taken as a difference so it cannot drift from `TotalIn`
  by a rounding step.
* The percentage measures against `Baseline` (`StartedWith + AddedSince`), not
  against the opening balance alone: money added is capital at risk too.
* Withdrawals need no special handling. Selling turns an asset into cash and the
  cash stays counted in `Now`, so the balance does not fall and nothing has to be
  added back. Money genuinely spent out of the portfolio is not recorded at all.
* The "you added" column exists so the subtraction is **visible**. A reader who
  cannot see why the profit is smaller than the balance grew will assume the
  figure is wrong, and the sentence underneath spells the same thing out.

### 14. Commission

* Kept in its own `Fee` column, never folded into `AveragePrice`. Folding it in
  would keep the totals right while corrupting the one number the row exists to
  record — "I bought at 143.85" has to stay 143.85 or it can never be checked
  against a broker statement again.
* `PortfolioItem.TotalCost` is price × quantity **plus** the fee, and every profit
  figure downstream measures against it: `PositionGroup`, `AssetContribution`,
  `CategoryPerformance`, `CashFlowLedger`, `PortfolioSeriesBuilder`, `RealReturn`
  and the headline cards. Adding a new one means using `TotalCost`, not
  recomputing price × quantity.
* **A partial sale apportions the purchase fee.** Selling a quarter of a lot takes
  a quarter of what it cost to buy, the sold share moves onto the `Sales` row as
  `BuyFee`, and the rest stays with the position. Charging the whole fee against
  the first partial sale would overstate that trade's loss and leave the units
  still held looking free. `UndoSale` puts it back.
* Selling commission comes out of the proceeds, but the per-unit `SellPrice` stays
  gross — it is checked against the market price to catch typos, and netting a fee
  off it would make every sale look like it happened below the market.

### 15. Currency, inflation and benchmarks

* `CurrencyEffect` splits a foreign holding's return using
  `value / cost = (asset return in local currency) × (rate at purchase / rate now)`.
  The asset's share is taken as the **remainder** so the two parts add back to the
  total exactly; computed independently they leave a cross-term unaccounted for.
* The rate on each purchase date comes from `PortfolioHistoryService.GetRateHistoryAsync`,
  which shares the chart's cache. Never use today's rate for a past purchase — it
  folds the entire currency move into whatever else is being measured.
* `RealReturn` is **off until a rate is entered**. There is no reliable free feed
  for Turkish CPI, and a guessed or stale figure would be wrong in a way nobody
  could see. Inflation compounds over the exact days held, not whole years, or a
  young portfolio would show none at all. Sale proceeds are held flat afterwards:
  cash does not compound, and pretending otherwise is exactly the illusion that
  makes selling into a weakening currency feel safe.
* `PortfolioSeriesBuilder.BuildBenchmark` matches **every purchase** with a
  notional purchase of the benchmark on the same day. Scaling the starting balance
  by the benchmark's return over the window would credit money added last week
  with a year of its gains — on a rising benchmark that alone decides which line
  wins. A holding older than the fetched window is measured from the start of it
  rather than dropped (`EntryCloseOn`).

### 16. Dividends

* `DividendEstimate.CanPayDividends` filters by **symbol shape**, not catalog
  category, so it also holds for a hand-typed ticker. Crypto pairs, `=F`, `=X`,
  `^` and `-GRAM` are skipped: it turns a thirteen-request lookup into four or
  five, each of which can otherwise sit on a twenty-second timeout.
* Entitlement follows the **ex-dividend date**: a payment before the purchase date
  is not earned, and the boundary is inclusive.
* Nothing is written automatically. The estimate cannot know about withholding
  tax, a payment the broker has not passed on, or a figure copied from a real
  statement — so `DividendReviewWindow` proposes and the user accepts.

### 17. Notifications

* Alerts show a `NotificationWindow` in the corner, not a `MessageBox`. The modal
  version was wrong twice over: it took keyboard focus from whatever the user was
  doing, and it blocked the refresh loop until dismissed — so an alert firing on
  an unattended machine froze prices until somebody clicked OK.
* `ShowActivated="False"` keeps the keyboard where it was; `FlashWindowEx` with
  `FLASHW_TIMERNOFG` covers the case where the notice is behind something or
  nobody is at the desk. Hovering pauses the countdown.

### 18. Settings

* `Settings` is a key/value table: inflation rate, benchmark choice, allocation
  targets. They belong to the **portfolio**, not the machine, so they travel with a
  backup — which is right, because they describe how this portfolio is read.
* Numeric values are written and read through `GetDecimalSetting` /
  `SetDecimalSetting`, which pin the invariant culture. A value stored as "32,5"
  on a Turkish machine must not come back as 325 somewhere else.
* `AllocationTarget` stores as `"Crypto=40;Commodities=30"` and skips anything
  unparseable rather than throwing: a corrupted setting should cost the feature,
  not the app. Targets are **not** forced to add to 100 — someone may deliberately
  leave a slice unplanned, and refusing to save would lose the work.

### 19. Backups

* `BackupService.WriteTo` uses SQLite's `VACUUM INTO`, not `File.Copy`. A plain
  copy taken mid-write can capture a half-applied transaction and misses the
  journal sidecar it would need to be readable.
* **`SqliteConnection.ClearAllPools()` before overwriting the live file.** Pooled
  connections hold the old file and a cache of its pages; without this the next
  query is served from a pooled handle and the restore appears to do nothing.
  This was a real bug, caught by a test.
* A restore takes a safety copy first and verifies the source has a `Portfolio`
  table before touching anything. Picking the wrong backup is the most destructive
  thing the app can do and the files differ only by a date in the name.
* Daily backups prune to the last 7; a `before-restore-` copy is never pruned.

### 20. XAML resources

* `XamlResourceTests` reads every `.xaml` as text and checks each
  `{StaticResource X}` against the `x:Key`s that exist. This is the one class of
  mistake the compiler does not catch: a renamed brush builds fine and throws when
  the window is first shown — which for a dialog that opens rarely can be a long
  way from the change that broke it.
* `NotificationWindow` is checked separately against **App.xaml alone**, because it
  is shown from code with no owner and no local resource dictionary.

## 🚀 Terminal commands

| Task | Command |
| :--- | :--- |
| **Build** | `dotnet build` |
| **Run** | `dotnet run --project NexusFolio` |
| **Test** | `dotnet test NexusFolio.Tests` |
| **Inspect the database** | `python inspect_database.py` |
