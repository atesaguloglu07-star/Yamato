using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

public class PortfolioItem : INotifyPropertyChanged
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;

    private string _companyName = string.Empty;
    public string CompanyName
    {
        get => _companyName;
        set { if (_companyName != value) { _companyName = value; OnPropertyChanged(); } }
    }

    private decimal _quantity;

    /// <summary>
    /// The amount held. NOT an integer: 0.0025 BTC or 1.234567 fund units have to
    /// be enterable. This number stays fixed while prices move, which is why it is
    /// the portfolio's primary data — "how much did I spend" is derived from it.
    ///
    /// Raises change notifications because a sale or an edit alters it while the row
    /// is on screen. Without them the table kept showing the old quantity until the
    /// app was restarted, even though the database was already correct.
    /// </summary>
    public decimal Quantity
    {
        get => _quantity;
        set
        {
            if (_quantity == value) return;
            _quantity = value;
            OnPropertyChanged();
            NotifyValueChanged();
        }
    }

    /// <summary>Quantity as shown in the table: 3 shares render "3", 0.0025 BTC renders "0.0025".</summary>
    public string QuantityFormatted => PriceFormat.Quantity(Quantity);

    private decimal _fee;

    /// <summary>
    /// Brokerage commission and exchange fees paid to open this lot, in USD.
    ///
    /// Kept beside the price rather than folded into it. Folding it in would keep the
    /// totals right while quietly corrupting the one number the row exists to record:
    /// "I bought at 143.85" has to stay 143.85, or it can never be checked against a
    /// broker statement again.
    ///
    /// It is not a rounding detail. A 0.2% commission on a $3.57 position is more than
    /// a day's movement, and without it every profit figure in the app reads better
    /// than the money in the account.
    /// </summary>
    public decimal Fee
    {
        get => _fee;
        set
        {
            if (_fee == value) return;
            _fee = value;
            OnPropertyChanged();
            NotifyValueChanged();
        }
    }

    /// <summary>What the position actually cost: the units plus what it took to buy them.</summary>
    public decimal TotalCost => (AveragePrice * Quantity) + Fee;

    /// <summary>Cost per unit including the commission — the real break-even price.</summary>
    public decimal EffectiveUnitCost => Quantity > 0 ? TotalCost / Quantity : AveragePrice;

    private decimal _averagePrice;
    public decimal AveragePrice
    {
        get => _averagePrice;
        set
        {
            if (_averagePrice == value) return;
            _averagePrice = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AveragePriceFormatted));
            NotifyValueChanged();
        }
    }

    private DateTime _purchaseDate = DateTime.Now;

    /// <summary>
    /// When this lot was bought. Editing it has to redraw the "held" column as well:
    /// how long a position has been held, and the annualised return derived from it,
    /// are both computed from this date rather than stored.
    /// </summary>
    public DateTime PurchaseDate
    {
        get => _purchaseDate;
        set
        {
            if (_purchaseDate == value) return;
            _purchaseDate = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HoldingDays));
            OnPropertyChanged(nameof(HoldingLabel));
            OnPropertyChanged(nameof(AnnualizedReturn));
            OnPropertyChanged(nameof(AnnualizedLabel));
        }
    }

    /// <summary>
    /// Everything on the row that depends on quantity or cost. Editing a position or
    /// selling part of it changes these while the row is visible.
    /// </summary>
    private void NotifyValueChanged()
    {
        OnPropertyChanged(nameof(QuantityFormatted));
        OnPropertyChanged(nameof(HasPrice));
        OnPropertyChanged(nameof(CurrentPriceFormatted));
        OnPropertyChanged(nameof(TotalCost));
        OnPropertyChanged(nameof(CurrentValue));
        OnPropertyChanged(nameof(ProfitLoss));
        OnPropertyChanged(nameof(ProfitLossPercentage));
        OnPropertyChanged(nameof(ProfitLossFormatted));
        OnPropertyChanged(nameof(ProfitLossPercentageFormatted));
        OnPropertyChanged(nameof(ProfitLossColor));
        OnPropertyChanged(nameof(ProfitLossBgColor));
        OnPropertyChanged(nameof(EarningsSentence));
    }

    /// <summary>Everything derived from today's move. Both ends of it can change independently.</summary>
    private void NotifyDailyChange()
    {
        OnPropertyChanged(nameof(DailyChangePercentage));
        OnPropertyChanged(nameof(DailyChangeAmount));
        OnPropertyChanged(nameof(DailyChangeFormatted));
        OnPropertyChanged(nameof(DailyChangeArrow));
        OnPropertyChanged(nameof(DailyChangeColor));
    }


    private decimal _currentPrice;
    public decimal CurrentPrice
    {
        get => _currentPrice;
        set
        {
            if (_currentPrice != value)
            {
                _currentPrice = value;
                OnPropertyChanged();
                NotifyValueChanged();
                NotifyDailyChange();
            }
        }
    }

    // Previous close (USD). Kept so the daily change can be calculated.
    private decimal _previousClose;
    public decimal PreviousClose
    {
        get => _previousClose;
        set
        {
            if (_previousClose != value)
            {
                _previousClose = value;
                OnPropertyChanged();
                NotifyDailyChange();
            }
        }
    }

    public decimal DailyChangePercentage =>
        PreviousClose > 0 ? (CurrentPrice - PreviousClose) / PreviousClose * 100 : 0;

    /// <summary>What today's move is worth on this lot, in money rather than percent.</summary>
    public decimal DailyChangeAmount =>
        PreviousClose > 0 ? (CurrentPrice - PreviousClose) * Quantity : 0m;

    public string DailyChangeFormatted =>
        PreviousClose > 0 ? $"{DailyChangePercentage:+0.00;-0.00;0.00}%" : "-";

    /// <summary>Direction as a shape as well as a colour, for the same reason as everywhere else.</summary>
    public string DailyChangeArrow =>
        PreviousClose <= 0 ? string.Empty : DailyChangePercentage >= 0 ? "▲" : "▼";

    public string DailyChangeColor =>
        PreviousClose <= 0 ? "#64748B" : DailyChangePercentage >= 0 ? "#34D399" : "#F87171";

    /// <summary>
    /// True when the price is entered by hand instead of fetched.
    ///
    /// Turkish mutual funds (TEFAS: AFA, YAY, IPJ...) are not on Yahoo, and TEFAS
    /// itself blocks automated access. Rather than leave those holdings out of the
    /// portfolio, the price is supplied by the user. Rows marked this way are never
    /// sent to the data source — which also means a fund code can never be matched
    /// against an unrelated stock that happens to share it.
    /// </summary>
    private bool _isManualPrice;
    public bool IsManualPrice
    {
        get => _isManualPrice;
        set
        {
            if (_isManualPrice == value) return;
            _isManualPrice = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PriceSourceLabel));
            OnPropertyChanged(nameof(NeedsManualPrice));
            NotifyValueChanged();
        }
    }

    private bool _isPriceUnavailable;

    /// <summary>
    /// Set when a completed refresh produced no price for this symbol.
    ///
    /// This is the difference between "not fetched yet" and "never going to
    /// arrive". A holding the data source does not carry — a fund code, a
    /// delisted ticker, a typo — used to sit in the table showing "-" forever,
    /// counted as worth nothing in the total, with nothing on screen explaining
    /// why the portfolio looked smaller than it is.
    /// </summary>
    public bool IsPriceUnavailable
    {
        get => _isPriceUnavailable;
        set
        {
            if (_isPriceUnavailable == value) return;
            _isPriceUnavailable = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsManualPrice));
            NotifyValueChanged();
        }
    }

    /// <summary>
    /// The row is unpriced and nobody has supplied a price for it. Hand-priced
    /// rows are excluded: a price was entered on purpose, so nothing is missing.
    /// </summary>
    public bool NeedsManualPrice => IsPriceUnavailable && !IsManualPrice;

    /// <summary>True when this position can be valued at all.</summary>
    public bool HasPrice => CurrentPrice > 0;

    private decimal _manualPrice;

    /// <summary>The hand-entered price, in USD. Only meaningful when <see cref="IsManualPrice"/>.</summary>
    public decimal ManualPrice
    {
        get => _manualPrice;
        set
        {
            if (_manualPrice != value)
            {
                _manualPrice = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PriceSourceLabel));
            }
        }
    }

    /// <summary>Marks hand-entered rows in the table so their price is not mistaken for live.</summary>
    public string PriceSourceLabel => IsManualPrice ? "manual" : string.Empty;

    private int _priceDelayMinutes;

    /// <summary>
    /// How far behind this asset's price is, in minutes, according to the source.
    ///
    /// Not every market is quoted live. Yahoo delays Borsa Istanbul by around half an
    /// hour while crypto, US equities and FX come through immediately — so a screen
    /// refreshed a second ago can be showing a BIST price from 36 minutes back. The
    /// app used to present both with identical confidence, and the only way to find
    /// out was to compare it against a broker's screen and conclude the app was
    /// broken.
    /// </summary>
    public int PriceDelayMinutes
    {
        get => _priceDelayMinutes;
        set
        {
            if (_priceDelayMinutes == value) return;
            _priceDelayMinutes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPriceDelayed));
            OnPropertyChanged(nameof(PriceDelayNote));
        }
    }

    /// <summary>
    /// Worth telling the user about. A minute or two is the ordinary lag of any
    /// quote; flagging that would put a warning on every row permanently, which is
    /// the same as flagging none.
    /// </summary>
    public const int DelayWorthMentioning = 5;

    public bool IsPriceDelayed => !IsManualPrice && HasPrice && PriceDelayMinutes >= DelayWorthMentioning;

    public string PriceDelayNote => IsPriceDelayed
        ? PriceDelayMinutes >= 60
            ? $"{PriceDelayMinutes / 60}h {PriceDelayMinutes % 60}m behind"
            : $"{PriceDelayMinutes} min behind"
        : string.Empty;

    /// <summary>
    /// The group this purchase belongs to. Several purchases of one asset are shown
    /// under a single summary, so the table answers "how much do I hold in total"
    /// without losing what each individual purchase cost.
    /// </summary>
    public PositionGroup? Group { get; set; }

    /// <summary>How long this particular purchase has been held.</summary>
    public int HoldingDays => Math.Max(0, (DateTime.Now.Date - PurchaseDate.Date).Days);

    /// <summary>
    /// Return at an annual rate — what this holding would come to over a year if it
    /// carried on the way it has.
    /// </summary>
    public decimal? AnnualizedReturn =>
        TotalCost <= 0 ? null : Annualize(ProfitLossPercentage, HoldingDays);

    /// <summary>
    /// Below this, no annual rate is reported at all.
    ///
    /// Three months rather than the week it used to be. A week was nowhere near
    /// enough: a holding up 23% over seven days came out as +1,197% a year, which is
    /// not a forecast anybody would defend, printed in the same quiet grey as the
    /// figures that are. The shorter the window, the more the number is a single
    /// week's noise multiplied by fifty-two — and the multiplication is what makes it
    /// look like a finding.
    /// </summary>
    public const int MinimumDaysToAnnualize = 90;

    /// <summary>
    /// Compounds a return out to a year.
    ///
    /// Compounded, not scaled. Multiplying a period return by 365/days is simple
    /// interest and answers a different question: 1% a month is 12.68% a year, not
    /// 12%, and the gap widens with every point of return. "Annualized" has one
    /// accepted meaning and this is it.
    ///
    /// Done in double because decimal has no Pow, and returned as decimal to match
    /// everything it will be displayed beside.
    /// </summary>
    /// <param name="percentage">The return over the period, as a percentage.</param>
    /// <param name="days">How long the period was.</param>
    /// <returns>The annual rate as a percentage, or null when the period is too short to say.</returns>
    public static decimal? Annualize(decimal percentage, int days)
    {
        if (days < MinimumDaysToAnnualize) return null;

        var growth = 1m + (percentage / 100m);

        // Everything lost. Compounding zero or less has no real answer, and -100% a
        // year is both the truth and the floor: you cannot lose more than all of it.
        if (growth <= 0m) return -100m;

        return (decimal)((Math.Pow((double)growth, 365.0 / days) - 1.0) * 100.0);
    }

    public string HoldingLabel => HoldingDays switch
    {
        0 => "today",
        1 => "1 day",
        _ => $"{HoldingDays} days"
    };

    public string AnnualizedLabel =>
        AnnualizedReturn is { } annual ? $"{annual:+0.0;-0.0;0.0}%/yr" : "—";

    // Dividend income
    private decimal _dividendIncome;
    public decimal DividendIncome
    {
        get => _dividendIncome;
        set
        {
            if (_dividendIncome == value) return;
            _dividendIncome = value;
            OnPropertyChanged();
            NotifyValueChanged();
        }
    }
    
    // Measured against what the position cost to open, commission included. Against
    // the bare price instead, a lot could report a profit while the account was down
    // by the fee — which is the number that matters and the one that was missing.
    public decimal ProfitLoss => (CurrentValue - TotalCost) + DividendIncome;
    public decimal ProfitLossPercentage => TotalCost > 0 ? (ProfitLoss / TotalCost) * 100 : 0;

    /// <summary>What this one purchase is worth today.</summary>
    public decimal CurrentValue => CurrentPrice * Quantity;

    private string _note = string.Empty;

    /// <summary>
    /// Why this was bought, in the buyer's own words.
    ///
    /// The most expensive thing a portfolio loses is the reasoning. Six months on,
    /// a position that is down 20% is either a thesis playing out slowly or a
    /// mistake, and the numbers on the row cannot tell those apart — only the
    /// sentence written at the time can, and it is the one thing the app never
    /// asked for.
    /// </summary>
    public string Note
    {
        get => _note;
        set
        {
            var incoming = value ?? string.Empty;
            if (_note == incoming) return;

            _note = incoming;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNote));
        }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    // UI Helpers
    public string CurrentPriceFormatted => HasPrice ? $"$ {PriceFormat.Money(CurrentPrice)}" : "—";
    public string AveragePriceFormatted => $"$ {PriceFormat.Money(AveragePrice)}";

    /// <summary>
    /// The whole story of one purchase in a sentence, for the row's tooltip: what it
    /// cost, what it is worth, and the difference. The columns carry the same numbers
    /// but spread across the row, and reading "0.1 · $ 143.85 · $ 140.00 · -$ 0.39"
    /// left to right is arithmetic the reader should not have to do.
    /// </summary>
    public string EarningsSentence
    {
        get
        {
            var spent = $"Paid $ {PriceFormat.Money(AveragePrice)} × {QuantityFormatted} = $ {AveragePrice * Quantity:N2}";

            if (Fee > 0)
                spent += $"\nPlus $ {Fee:N2} commission — $ {TotalCost:N2} all in, " +
                         $"or $ {PriceFormat.Money(EffectiveUnitCost)} a unit to break even.";

            if (!HasPrice)
                return $"{spent}\nNo price for this asset yet, so what it is worth now is unknown.";

            var line = $"{spent}\nWorth $ {CurrentValue:N2} today  ({ProfitLossFormatted}, {ProfitLossPercentageFormatted})";

            if (DividendIncome > 0) line += $"\nIncluding $ {DividendIncome:N2} of dividends collected.";

            // Last, and set apart. The figures above are what happened; this is what
            // was expected to happen, and holding the two together is the only way a
            // position can be judged rather than just totalled.
            if (HasNote) line += $"\n\n“{Note}”";

            return line;
        }
    }

    // Profit is only reported when there is a price to compute it from. An
    // unpriced holding is worth zero arithmetically, which came out as a
    // confident "-100%" — a wrong answer stated in the same style as the right
    // ones. Saying nothing is the honest output.
    public string ProfitLossFormatted => !HasPrice
        ? "—"
        : ProfitLoss >= 0 ? $"+$ {ProfitLoss:N2}" : $"-$ {Math.Abs(ProfitLoss):N2}";

    public string ProfitLossPercentageFormatted => !HasPrice
        ? string.Empty
        : ProfitLossPercentage >= 0 ? $"+{ProfitLossPercentage:F2}%" : $"{ProfitLossPercentage:F2}%";

    public string ProfitLossColor => !HasPrice ? "#94A3B8" : ProfitLoss >= 0 ? "#10B981" : "#EF4444";
    public string ProfitLossBgColor => !HasPrice ? "#1E293B" : ProfitLoss >= 0 ? "#064E3B" : "#7F1D1D";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
