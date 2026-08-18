using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Checks that every StaticResource a screen asks for actually exists.
///
/// This is the one class of mistake in this app that the compiler does not catch and
/// no other test reaches: a XAML file naming a brush or style that was renamed, or
/// that only ever existed in another file, builds perfectly and then throws
/// at the moment the window is first shown. For a dialog that opens rarely — a
/// notification that fires when an alert triggers, say — that can be a long way from
/// the change that broke it.
///
/// Reading the files as text rather than instantiating the windows is deliberate:
/// WPF needs an STA thread and a live Application to resolve resources, which makes
/// for a fragile test that fails for reasons unrelated to the thing being checked.
/// </summary>
public class XamlResourceTests
{
    /// <summary>
    /// Walks up from the test binaries to the source folder. The XAML is not copied
    /// to the output directory, so it has to be read from the repository.
    /// </summary>
    private static string SourceFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var i = 0; i < 8 && directory != null; i++)
        {
            var candidate = Path.Combine(directory.FullName, "NexusFolio", "App.xaml");
            if (File.Exists(candidate)) return Path.Combine(directory.FullName, "NexusFolio");

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find the NexusFolio source folder from " + AppContext.BaseDirectory);
    }

    private static IReadOnlyList<string> XamlFiles(string folder) =>
        Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

    private static readonly Regex KeyPattern = new(@"x:Key=""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex UsePattern = new(@"\{StaticResource\s+([^}""\s]+)\s*\}", RegexOptions.Compiled);

    [Fact]
    public void EveryStaticResourceUsedIsDefinedSomewhere()
    {
        var folder = SourceFolder();
        var files = XamlFiles(folder);

        Assert.NotEmpty(files);

        // Application resources are visible everywhere; a window's own resources are
        // visible to that window. Collecting both into one set is looser than WPF's
        // real lookup, which is the right way round: this catches names that exist
        // nowhere, and never fails on a name that exists but is out of scope.
        var defined = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            foreach (Match match in KeyPattern.Matches(File.ReadAllText(file)))
                defined.Add(match.Groups[1].Value);
        }

        var missing = new List<string>();

        foreach (var file in files)
        {
            foreach (Match match in UsePattern.Matches(File.ReadAllText(file)))
            {
                var key = match.Groups[1].Value;
                if (!defined.Contains(key)) missing.Add($"{Path.GetFileName(file)} → {key}");
            }
        }

        Assert.True(missing.Count == 0,
            "These XAML files reference resources that do not exist:\n" + string.Join("\n", missing.Distinct()));
    }

    [Fact]
    public void EveryWindowWithCodeBehindHasItsXaml()
    {
        // A .xaml.cs whose .xaml was renamed still compiles — the partial class just
        // never gets its InitializeComponent, and the window fails when constructed.
        var folder = SourceFolder();

        var orphans = Directory.GetFiles(folder, "*.xaml.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => !File.Exists(f[..^3]))   // strip ".cs"
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(orphans.Count == 0, "Code-behind without XAML: " + string.Join(", ", orphans));
    }

    [Fact]
    public void TheNotificationWindowUsesOnlyApplicationLevelResources()
    {
        // It is shown from code with no owner and no local resource dictionary, so
        // anything it names has to come from App.xaml. Checked on its own because it
        // opens only when an alert fires, which is exactly when a missing resource is
        // least convenient to discover.
        var folder = SourceFolder();

        var appKeys = new HashSet<string>(
            KeyPattern.Matches(File.ReadAllText(Path.Combine(folder, "App.xaml")))
                .Select(m => m.Groups[1].Value),
            StringComparer.Ordinal);

        var notification = Path.Combine(folder, "NotificationWindow.xaml");
        Assert.True(File.Exists(notification), "NotificationWindow.xaml is missing.");

        var missing = UsePattern.Matches(File.ReadAllText(notification))
            .Select(m => m.Groups[1].Value)
            .Where(key => !appKeys.Contains(key))
            .Distinct()
            .ToList();

        Assert.True(missing.Count == 0,
            "NotificationWindow references resources App.xaml does not define: " + string.Join(", ", missing));
    }
}
