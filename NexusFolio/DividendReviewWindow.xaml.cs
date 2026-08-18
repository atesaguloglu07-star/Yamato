using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using NexusFolio.Models;

namespace NexusFolio;

/// <summary>One estimate with a tick beside it. Bound two-way, so the tick sticks.</summary>
public class DividendChoice
{
    public DividendEstimate Estimate { get; init; } = new();

    /// <summary>Ticked by default: the common case is a payment nobody recorded.</summary>
    public bool Apply { get; set; } = true;
}

/// <summary>
/// Shows what the payment history implies against what is recorded, and applies only
/// what is ticked.
///
/// Nothing is written without this step. The estimate cannot know about withholding
/// tax, a payment the broker has not passed on, or a figure the user copied from an
/// actual statement — and overwriting that last one silently would replace a fact
/// with a guess.
/// </summary>
public partial class DividendReviewWindow : Window
{
    private readonly ObservableCollection<DividendChoice> _choices = new();

    /// <summary>Position id → the dividend total to store, for the ticked rows only.</summary>
    public IReadOnlyDictionary<int, decimal> Accepted { get; private set; } =
        new Dictionary<int, decimal>();

    public DividendReviewWindow(IReadOnlyList<DividendEstimate> estimates)
    {
        InitializeComponent();

        foreach (var estimate in estimates)
            _choices.Add(new DividendChoice { Estimate = estimate });

        EstimateList.ItemsSource = _choices;

        var total = estimates.Sum(e => e.Difference);

        SubtitleText.Text =
            $"{Describe(estimates.Count)} with dividends the app has not recorded, " +
            $"worth {(total >= 0 ? "+" : "-")}$ {System.Math.Abs(total):N2} in total. " +
            "Untick anything you would rather keep as it is.";
    }

    private static string Describe(int count) =>
        count == 1 ? "1 holding" : $"{count} holdings";

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        Accepted = _choices
            .Where(c => c.Apply)
            .ToDictionary(c => c.Estimate.PortfolioId, c => c.Estimate.Estimated);

        DialogResult = true;
        Close();
    }
}
