using System;
using System.IO;

namespace NexusFolio.Tests;

/// <summary>
/// A temporary folder of its own for each test. Tests must never touch the user's
/// real portfolio at %LOCALAPPDATA%\NexusFolio — that is the whole reason this
/// class exists.
/// </summary>
public sealed class TempWorkspace : IDisposable
{
    public string Root { get; }

    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "NexusFolioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>Builds a path inside the workspace. The file need not exist.</summary>
    public string Combine(params string[] parts) =>
        Path.Combine(Root, Path.Combine(parts));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A file may still be open; cleanup is skipped and left to the OS.
        }
    }
}
