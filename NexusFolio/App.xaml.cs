using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

namespace NexusFolio;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Culture is set BEFORE base.OnStartup on purpose: that call follows
        // StartupUri and builds MainWindow, so anything configured after it arrives
        // too late — the DatePicker had already picked up the machine's format.
        ApplyEnglishFormatting();

        base.OnStartup(e);
    }

    /// <summary>
    /// The app is written in English, so its numbers and dates are formatted in
    /// English too — regardless of the machine's regional settings. Without this a
    /// Turkish Windows install renders prices as "96.000,00" and dates as
    /// "13.08.2026" inside an otherwise English interface.
    ///
    /// This only affects OUTPUT. Input stays forgiving: NumberInput accepts both
    /// "0.0025" and "0,0025", because people paste values from anywhere.
    /// </summary>
    private static void ApplyEnglishFormatting()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");

        // DefaultThreadCurrentCulture only reaches threads created afterwards, so the
        // UI thread that is already running has to be set explicitly as well.
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;

        // WPF controls (DatePicker, validation messages) read their own Language
        // property rather than the thread culture, so it has to be set separately.
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
    }
}
