using System.Globalization;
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
        base.OnStartup(e);

        // The app is written in English, so its numbers and dates are formatted in
        // English too — regardless of the machine's regional settings. Without this
        // a Turkish Windows install would render prices as "96.000,00" inside an
        // otherwise English interface.
        //
        // Note this only affects OUTPUT. Input stays forgiving: NumberInput accepts
        // both "0.0025" and "0,0025", because users paste values from anywhere.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

        // WPF controls (DatePicker, validation messages) read their own Language
        // property rather than the thread culture, so it has to be set separately.
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("en-US")));
    }
}
