using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

/// <summary>
/// One editable target on the settings screen: a category and the share meant for it.
///
/// The text is kept as typed rather than parsed on every keystroke. Parsing as you
/// go means a half-finished "4" becomes 4% and the row jumps, and clearing a field
/// to retype it briefly means zero. It is read once, when Save is pressed.
/// </summary>
public class TargetInputRow : INotifyPropertyChanged
{
    public string Category { get; init; } = string.Empty;

    /// <summary>What this category holds today, so the target is set against something.</summary>
    public string CurrentNote { get; init; } = string.Empty;

    private string _targetText = string.Empty;
    public string TargetText
    {
        get => _targetText;
        set
        {
            if (_targetText == value) return;
            _targetText = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
