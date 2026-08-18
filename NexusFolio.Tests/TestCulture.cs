using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;

namespace NexusFolio.Tests;

/// <summary>
/// Runs the tests in the culture the app actually runs in.
///
/// <c>App.OnStartup</c> pins the running app to en-US so a Turkish Windows install
/// does not render prices as "96.000,00" inside an otherwise English interface. The
/// test host does no such thing, so it inherits the machine's regional settings —
/// and every assertion on a formatted figure passed or failed depending on whose
/// laptop it ran on. Formatting the same value two ways on two machines is exactly
/// what the app takes care to prevent; the tests should be held to it, not exempt
/// from it.
///
/// A module initializer rather than a fixture: this has to be in place before the
/// first test class is constructed, and there is no per-test setup to hang it on.
/// </summary>
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void Apply()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");

        // DefaultThreadCurrentCulture only reaches threads created afterwards, and
        // xUnit runs collections on its own — so the current thread is set as well.
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
    }
}
