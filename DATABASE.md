# Where the database lives

A map of every place portfolio data can be, so nothing gets lost and nothing gets
published by accident.

## The live database

```
%LOCALAPPDATA%\NexusFolio\portfolio.db
```

On a typical Windows install that expands to:

```
C:\Users\<you>\AppData\Local\NexusFolio\portfolio.db
```

This is the file the app reads and writes. It is **outside the project folder** on
purpose: holdings are personal data, and a file that never sits inside the git
repository cannot be committed by accident.

The path is not guessed at runtime — it is resolved in
`NexusFolio/Services/DatabaseService.cs` (`ResolveDatabasePath`). The app also
shows it, so you can always confirm what it is actually using.

## The legacy database

Older versions kept the database in the project folder itself:

```
<project folder>\Test.db
```

If that file still exists it is **not** in use. On first run the app copies it once
to the new location, and only when no `portfolio.db` exists yet
(`MigrateLegacyDatabase`). Two things to know:

- It is **copied, not moved**. If anything goes wrong the original stays where it was.
- An existing `portfolio.db` is **never overwritten**. Current data always wins.

The search climbs up to five folders from the running executable, because in
development the app runs out of `bin\Debug\net9.0-windows` while `Test.db` sits in
the project root.

`Test.db` is listed in `.gitignore`, so git no longer tracks it even though it may
still be on disk. If you no longer need it, deleting it is safe — but read the
warning below first.

> **Note on history:** `Test.db` was tracked by git until August 2026 and had been
> pushed to a public repository. Even with its rows deleted, SQLite kept the old
> values readable in freelist pages, which exposed real holdings. The history was
> rewritten with `git filter-repo` and force-pushed to purge it. Do not add any
> `.db` file back to the repository.

## What is inside

| Table | Holds |
|---|---|
| `Portfolio` | Your positions: symbol, company, quantity, average price, purchase date, dividend income, and whether the price is hand-entered |
| `Favorites` | Symbols starred on the Markets screen |
| `Alarms` | Price alerts, with target price and whether they have fired |
| `Sales` | Closed trades: what was sold, at what price, when it was bought and sold |

Selling writes to `Sales` and reduces (or removes) the `Portfolio` row **in one
transaction**. Doing only half of that would leave the portfolio quietly wrong — the
kind of error nobody notices until the numbers stop adding up.

`IsManualPrice` and `ManualPrice` cover assets no price feed carries — Turkish
TEFAS funds are not on Yahoo, and TEFAS blocks automated access. Those rows are
never sent to the price service, so a fund code can never be matched against an
unrelated stock that happens to share it.

`Quantity` is decimal, not an integer — 0.0025 BTC and 1.234567 fund units are
both valid, up to 8 decimal places. New databases declare the column `DECIMAL`;
older ones declare it `INTEGER` but still store fractions correctly, because
SQLite is dynamically typed. There is a test covering exactly that case.

## Inspecting it

```bash
python inspect_database.py               # reads the default location
python inspect_database.py <path>        # reads a specific file
```

It prints the schema and row counts, never the rows themselves — so its output
can be shared without exposing your positions.

## Backing it up

Copy `portfolio.db` anywhere outside the repository. Copy it while the app is
closed, so no write is in flight.

To restore, put the file back at `%LOCALAPPDATA%\NexusFolio\portfolio.db`.
