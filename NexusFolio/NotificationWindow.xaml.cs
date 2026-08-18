using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NexusFolio;

/// <summary>One line in a notification: an alert that fired, or anything else worth saying.</summary>
public class NotificationLine
{
    public string Headline { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;

    /// <summary>Direction as a shape, matching the rest of the app.</summary>
    public string Arrow { get; init; } = "▲";

    public string Color { get; init; } = "#34D399";
}

/// <summary>
/// A notice in the corner of the screen that does not interrupt anything.
///
/// Alerts used to arrive as a MessageBox, which is the wrong shape for them twice
/// over: it steals keyboard focus from whatever the user is actually doing, and it
/// blocks the app's own refresh loop until somebody clicks OK — so an alert that
/// fired while the machine was unattended froze prices until it was dismissed.
///
/// This shows without taking focus, sits above other windows so it is seen, flashes
/// the taskbar button for the case where it is not, and takes itself away.
/// </summary>
public partial class NotificationWindow : Window
{
    /// <summary>How long a notice stays before fading out on its own.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(12);

    private readonly DispatcherTimer _timer;
    private readonly Window? _owner;

    public NotificationWindow(string heading, IReadOnlyList<NotificationLine> lines, Window? owner = null)
    {
        InitializeComponent();

        _owner = owner;
        HeadingText.Text = heading;
        LineList.ItemsSource = lines;

        Loaded += (_, _) => MoveToCorner();

        _timer = new DispatcherTimer { Interval = Lifetime };
        _timer.Tick += (_, _) => Close();
        _timer.Start();

        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>
    /// Bottom-right of the work area — beside the system tray, where Windows puts its
    /// own notifications. WorkArea rather than screen bounds, so it does not sit
    /// underneath the taskbar.
    /// </summary>
    private void MoveToCorner()
    {
        var work = SystemParameters.WorkArea;

        Left = work.Right - ActualWidth - 12;
        Top = work.Bottom - ActualHeight - 12;
    }

    /// <summary>
    /// Pointing at it stops the countdown. Reading a notice should not be a race, and
    /// having one vanish mid-sentence is how a price gets misread.
    /// </summary>
    protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _timer.Stop();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _timer.Start();
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_owner != null)
        {
            if (_owner.WindowState == WindowState.Minimized) _owner.WindowState = WindowState.Normal;
            _owner.Activate();
        }

        Close();
    }

    /// <summary>
    /// Flashes a window's taskbar button until it is next brought to the front.
    ///
    /// The notice itself is Topmost, but a full-screen window can still cover it and
    /// the user may not be at the machine at all. This is the signal that survives
    /// both — and it is what Windows itself uses, so it needs no explaining.
    /// </summary>
    public static void FlashTaskbar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = FlashAll | FlashTimerNoForeground,
            Count = uint.MaxValue,
            Timeout = 0
        };

        FlashWindowEx(ref info);
    }

    // FLASHW_ALL (3): flash the caption and the taskbar button together.
    private const uint FlashAll = 3;

    // FLASHW_TIMERNOFG (12): keep flashing until the window comes to the foreground,
    // rather than for a fixed count. Someone away from the desk still finds it.
    private const uint FlashTimerNoForeground = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
