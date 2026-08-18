using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace NexusFolio.Services;

/// <summary>One backup file on disk.</summary>
public class BackupFile
{
    public string Path { get; init; } = string.Empty;
    public DateTime TakenAt { get; init; }
    public long Bytes { get; init; }

    public string Name => System.IO.Path.GetFileName(Path);
    public string TakenAtFormatted => TakenAt.ToString("MMM d, yyyy  HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Size in the largest unit that keeps the number readable.</summary>
    public string SizeFormatted => Bytes switch
    {
        < 1024 => $"{Bytes} B",
        < 1024 * 1024 => $"{Bytes / 1024.0:N0} KB",
        _ => $"{Bytes / (1024.0 * 1024.0):N1} MB"
    };
}

/// <summary>
/// Copies the portfolio database somewhere safe, and puts it back.
///
/// The database is a single file in one folder, and nothing in the app ever made a
/// second copy of it. A failed disk, a mistaken "delete all" or a bad restore of the
/// machine took the entire transaction history with it — and unlike prices, that
/// history cannot be fetched again from anywhere. It is the only thing in this app
/// that is genuinely irreplaceable.
/// </summary>
public class BackupService
{
    /// <summary>How many daily backups to keep before the oldest is dropped.</summary>
    public const int KeepDailyBackups = 7;

    private const string BackupFolderName = "backups";
    private const string DailyPrefix = "portfolio-";
    private const string SafetyPrefix = "before-restore-";

    private readonly string _databasePath;

    public string BackupFolder { get; }

    public BackupService(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("Database path cannot be empty.", nameof(databasePath));

        _databasePath = Path.GetFullPath(databasePath);

        var folder = Path.GetDirectoryName(_databasePath) ?? Directory.GetCurrentDirectory();
        BackupFolder = Path.Combine(folder, BackupFolderName);
    }

    /// <summary>
    /// Writes a consistent copy of the database to <paramref name="destination"/>.
    ///
    /// Uses SQLite's own VACUUM INTO rather than File.Copy. A plain copy taken while
    /// a write is in flight can capture a half-applied transaction, and it misses any
    /// journal or WAL sidecar the copy would need to be readable at all. VACUUM INTO
    /// asks the engine for a complete, self-contained database — which is exactly
    /// what a backup has to be.
    /// </summary>
    public void WriteTo(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination))
            throw new ArgumentException("Destination cannot be empty.", nameof(destination));

        var target = Path.GetFullPath(destination);

        var folder = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

        // VACUUM INTO refuses to overwrite, which is the safer default but not what
        // someone re-picking the same filename in a save dialog means by it.
        if (File.Exists(target)) File.Delete(target);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());

        connection.Open();

        // The path cannot be a parameter here — VACUUM INTO takes a literal. Doubling
        // the single quotes is the escape SQLite defines for a string literal, and the
        // value is a filesystem path chosen by the user, never free-form SQL.
        using var command = connection.CreateCommand();
        command.CommandText = $"VACUUM INTO '{target.Replace("'", "''")}'";
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Takes today's backup if one has not been taken yet, then prunes old ones.
    ///
    /// Called at startup. The point is that this needs no decision from anyone: a
    /// backup someone has to remember to make is a backup that exists until the first
    /// busy week. One a day is enough — the file is small and the data changes slowly.
    /// </summary>
    /// <returns>The path written, or null when today's backup already existed.</returns>
    public string? RunDailyBackup(DateTime now)
    {
        if (!File.Exists(_databasePath)) return null;

        Directory.CreateDirectory(BackupFolder);

        var target = Path.Combine(
            BackupFolder,
            $"{DailyPrefix}{now:yyyy-MM-dd}.db");

        if (File.Exists(target)) return null;

        WriteTo(target);
        Prune();
        return target;
    }

    /// <summary>
    /// Drops the oldest daily backups beyond <see cref="KeepDailyBackups"/>.
    ///
    /// Only the dated daily files are considered. A copy taken before a restore is
    /// left alone however old it is: that one exists precisely because something was
    /// about to be overwritten, and it is the last thing that should be tidied away.
    /// </summary>
    public void Prune()
    {
        var daily = ListFiles()
            .Where(f => Path.GetFileName(f.Path).StartsWith(DailyPrefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.TakenAt)
            .Skip(KeepDailyBackups)
            .ToList();

        foreach (var old in daily)
        {
            try
            {
                File.Delete(old.Path);
            }
            catch (IOException)
            {
                // A locked or already-removed file is not worth failing a backup over.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Every backup on disk, newest first.</summary>
    public IReadOnlyList<BackupFile> ListFiles()
    {
        if (!Directory.Exists(BackupFolder)) return Array.Empty<BackupFile>();

        return Directory.EnumerateFiles(BackupFolder, "*.db")
            .Select(path => new FileInfo(path))
            .Select(info => new BackupFile
            {
                Path = info.FullName,
                TakenAt = info.LastWriteTime,
                Bytes = info.Length
            })
            .OrderByDescending(f => f.TakenAt)
            .ToList();
    }

    /// <summary>
    /// Replaces the live database with a backup.
    ///
    /// A safety copy of what is being replaced is taken first, and this is not
    /// optional: restoring the wrong file is the single most destructive thing this
    /// app can do, and it is easiest to do by accident — the files differ only by a
    /// date in the name. That copy is what makes the mistake survivable.
    ///
    /// The -wal and -shm sidecars are removed with it. Leaving them behind pairs a
    /// restored database with another database's journal, which SQLite will happily
    /// apply on the next open.
    /// </summary>
    /// <returns>Where the replaced database was set aside.</returns>
    public string RestoreFrom(string source)
    {
        var backup = Path.GetFullPath(source);

        if (!File.Exists(backup))
            throw new FileNotFoundException("That backup no longer exists.", backup);

        VerifyReadable(backup);

        Directory.CreateDirectory(BackupFolder);

        var safety = Path.Combine(
            BackupFolder,
            $"{SafetyPrefix}{DateTime.Now:yyyy-MM-dd-HHmmss}.db");

        if (File.Exists(_databasePath)) WriteTo(safety);

        // Every connection this process has opened is still sitting in the pool,
        // holding the old file and a cache of its pages. Overwriting the file
        // underneath them does not invalidate any of that: the next query is served
        // from a pooled handle and returns the data that was just replaced, so a
        // restore appears to do nothing at all. Emptying the pool first is what makes
        // the swap actually take effect — and it releases the file lock that would
        // otherwise make the copy fail on Windows.
        SqliteConnection.ClearAllPools();

        File.Copy(backup, _databasePath, overwrite: true);

        foreach (var sidecar in new[] { _databasePath + "-wal", _databasePath + "-shm" })
        {
            if (File.Exists(sidecar)) File.Delete(sidecar);
        }

        return safety;
    }

    /// <summary>
    /// Confirms the file is a SQLite database holding a Portfolio table before
    /// anything is overwritten with it. Restoring an unrelated .db — or a corrupt
    /// one — would otherwise be discovered only after the real data was gone.
    /// </summary>
    private static void VerifyReadable(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Portfolio'";

        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            throw new InvalidOperationException("That file is not a NexusFolio backup — it has no Portfolio table.");
    }
}
