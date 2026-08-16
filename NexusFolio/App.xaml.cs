using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Shell;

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
        UseDarkTitleBars();
        EnableCaptionCommands();

        base.OnStartup(e);
    }

    /// <summary>
    /// Wires the close button that the dialog window template draws.
    ///
    /// Registered once for every Window rather than per dialog: a template cannot
    /// carry a Click handler, and repeating the same CommandBinding in four
    /// code-behind files is four chances to forget it in the fifth.
    /// </summary>
    private static void EnableCaptionCommands()
    {
        CommandManager.RegisterClassCommandBinding(
            typeof(Window),
            new CommandBinding(
                SystemCommands.CloseWindowCommand,
                (sender, _) => { if (sender is Window w) SystemCommands.CloseWindow(w); }));
    }

    /// <summary>
    /// Asks Windows to draw the title bar dark on every window the app opens.
    ///
    /// Without it a bright system-blue caption sits on top of a near-black
    /// interface — the one part of the window the app appeared not to have styled.
    /// The class handler covers dialogs as well as the main window, so nothing has
    /// to remember to opt in.
    /// </summary>
    private static void UseDarkTitleBars()
    {
        EventManager.RegisterClassHandler(
            typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnAnyWindowLoaded));
    }

    private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window) return;

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var enabled = 1;

        // Windows 10 renamed this attribute at build 18985. Trying the current value
        // first and falling back keeps older builds working; both calls are allowed
        // to fail, because a light title bar is a blemish and not a reason to crash.
        if (DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
    }

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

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
