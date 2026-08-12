using System;
using System.IO;

namespace BorsaTakipUI.Tests;

/// <summary>
/// Her test için geçici, kendine ait bir klasör. Testler kullanıcının gerçek
/// portföyüne (%LOCALAPPDATA%\NexusFolio) asla dokunmaz — bu sınıfın var olma sebebi budur.
/// </summary>
public sealed class TempWorkspace : IDisposable
{
    public string Root { get; }

    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "NexusFolioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>Çalışma alanı içinde bir yol üretir. Dosyanın var olması gerekmez.</summary>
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
            // Dosya hâlâ açıksa temizlik atlanır; geçici klasör işletim sistemine kalır.
        }
    }
}
