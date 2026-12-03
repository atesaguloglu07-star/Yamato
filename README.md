# Yamato

Yamato is a desktop app to track your own portfolio. (It used to be called NexusFolio, so the code and folders still say NexusFolio. That's fine.)

Everything is shown in US dollars. Turkish (BIST) stocks are converted with the live USD/TRY rate, so you can compare all your stuff in one place.

It is built with C# and WPF on .NET 9. Data is stored in SQLite (with Dapper).

## What it can do

- Add your own buys with price, quantity, date and broker fee. No fake demo data.
- Sell all or part of a position. Old sales are kept, not deleted.
- Edit any transaction if you typed something wrong.
- Prices from Yahoo Finance, refreshed every 10 seconds.
- Many assets: BIST stocks, US stocks, crypto, funds and ETFs, gold, indices, forex.
- Gram gold and silver, like in Turkey.
- Hand-priced assets (for example TEFAS funds that have no public price).
- Profit after fees.
- Dividends: the app looks for what you should have received and asks before saving.
- Inflation: enter a yearly rate and see what your money can really buy.
- Return split: how much came from the asset, and how much from the currency rate.
- Target allocation: set the share you want per category and see how far you drifted.
- Realized profit per year (no tax calculation, only the numbers).
- Price alerts, up or down.
- Charts for each asset and for your whole portfolio.
- Favorites and notes ("why did I buy this?").
- CSV export.
- Automatic backup of the database once a day. The last 7 are kept.

## How to run

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) and Windows (it is a WPF app).

```
dotnet run --project NexusFolio
```

Or just double-click `Start.bat`. It builds the app and starts it. If the build fails, it starts your last working build.

## Where your data lives

Your data is **not** in this repo. It is here:

```
%LOCALAPPDATA%\NexusFolio\portfolio.db
```

Backups are in `%LOCALAPPDATA%\NexusFolio\backups\`. More details are in [DATABASE.md](DATABASE.md).

## Tests

```
dotnet test NexusFolio.Tests
```

The tests use xUnit. They make their own temporary database, so your real data is safe.

## Heads up

- Prices come from Yahoo Finance's free public endpoints. They are not an official API. They can break, change or be slow at any time. Some prices (like BIST) can be late too.
- This is a personal project. It is not financial advice. Check important numbers with your broker.
