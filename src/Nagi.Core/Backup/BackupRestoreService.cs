using System.Globalization;
using System.IO.Compression;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;

namespace Nagi.Core.Backup;

public class BackupRestoreService : IBackupRestoreService
{
    private const string ArchiveRoot = PathConfiguration.ProfileName + "/";
    private const string SettingsFileName = "settings.json";

    private readonly IPathConfiguration _pathConfiguration;
    private readonly SettingsService _settingsService;
    private readonly IMusicPlaybackService _playback;
    private readonly ILibraryReset _libraryReset;
    private readonly IDispatcherService _dispatcher;
    private readonly ILogger<BackupRestoreService> _logger;

    public BackupRestoreService(
        IPathConfiguration pathConfiguration,
        SettingsService settingsService,
        IMusicPlaybackService playback,
        ILibraryReset libraryReset,
        IDispatcherService dispatcher,
        ILogger<BackupRestoreService> logger)
    {
        _pathConfiguration = pathConfiguration;
        _settingsService = settingsService;
        _playback = playback;
        _libraryReset = libraryReset;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    private string DatabaseFileName => Path.GetFileName(_pathConfiguration.DatabasePath);

    private IEnumerable<string> BackupDirectories =>
        _pathConfiguration.LibraryDirectories().Append(_pathConfiguration.RomanizationPacksPath);

    private IEnumerable<(string Path, bool IsDirectory)> RestoreTargets()
    {
        yield return (_pathConfiguration.DatabasePath, false);
        // Older backups may include the playback session. New snapshots omit it.
        foreach (var file in _pathConfiguration.PlaybackFiles()) yield return (file, false);
        foreach (var folder in BackupDirectories) yield return (folder, true);
    }

    public async Task<BackupResult> CreateBackupAsync(string destinationFolderPath)
    {
        try
        {
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var zipFilePath = Path.Combine(destinationFolderPath, $"Nagi_Backup_{timestamp}.zip");
            var pendingArchivePath = Path.Combine(destinationFolderPath, $".Nagi_Backup_{Guid.NewGuid():N}.tmp");
            try
            {
                await WriteArchiveAsync(Path.GetFullPath(pendingArchivePath)).ConfigureAwait(false);
                for (var suffix = 2; ; suffix++)
                {
                    try
                    {
                        File.Move(pendingArchivePath, zipFilePath);
                        break;
                    }
                    catch (IOException) when (File.Exists(zipFilePath))
                    {
                        zipFilePath = Path.Combine(destinationFolderPath, $"Nagi_Backup_{timestamp} ({suffix}).zip");
                    }
                }
            }
            finally
            {
                if (File.Exists(pendingArchivePath)) File.Delete(pendingArchivePath);
            }

            var fileInfo = new FileInfo(zipFilePath);
            var sizeMb = fileInfo.Length / (1024.0 * 1024.0);

            _logger.LogInformation("Backup created successfully at {Path}. Size: {Size} MB", zipFilePath, sizeMb);

            return new BackupResult(true, zipFilePath, sizeMb);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create backup.");
            return new BackupResult(false, null, 0);
        }
    }

    public async Task<RestoreResult> RestoreFromBackupAsync(string backupFilePath)
    {
        try
        {
            await using var archive = await ZipFile.OpenAsync(backupFilePath, ZipArchiveMode.Read).ConfigureAwait(false);
            if (!IsCurrentBackup(archive))
            {
                return new RestoreResult(false, Resources.Strings.Backup_InvalidFile);
            }

            var destinationDirectory = new DirectoryInfo(Path.GetFullPath(_pathConfiguration.AppDataRoot));
            destinationDirectory.Create();

            var destinationParent = destinationDirectory.Parent?.FullName
                ?? throw new InvalidOperationException("The application data directory must have a parent directory.");
            var transactionPath = Path.Combine(
                destinationParent,
                $".{destinationDirectory.Name}.restore-{Guid.NewGuid():N}");
            var stagingPath = Path.Combine(transactionPath, "incoming");
            var incomingPath = Path.Combine(stagingPath, PathConfiguration.ProfileName);
            var rollbackPath = Path.Combine(transactionPath, "rollback");
            var preserveTransaction = false;

            try
            {
                Directory.CreateDirectory(rollbackPath);
                await archive.ExtractToDirectoryAsync(stagingPath).ConfigureAwait(false);

                var existingDatabase = _pathConfiguration.DatabasePath;
                var incomingDatabase = Path.Combine(incomingPath, DatabaseFileName);
                var incomingSettings = Path.Combine(incomingPath, SettingsFileName);
                var hasDatabase = File.Exists(incomingDatabase);
                if (Directory.Exists(incomingSettings) || ProfilePaths.DatabaseSidecars(incomingDatabase).Any(EntryExists)
                    || hasDatabase && ProfilePaths.DatabaseSidecars(existingDatabase).Any(Directory.Exists))
                    return new RestoreResult(false, Resources.Strings.Backup_InvalidFile);

                var items = new List<(string Source, string Destination)>();
                foreach (var (destination, isDirectory) in RestoreTargets())
                {
                    var source = Path.Combine(incomingPath, Path.GetFileName(destination));
                    if (!EntryExists(source)) continue;
                    if (isDirectory
                        ? File.Exists(source) || File.Exists(destination)
                        : Directory.Exists(source) || Directory.Exists(destination))
                        return new RestoreResult(false, Resources.Strings.Backup_InvalidFile);
                    items.Add((source, destination));
                }

                Action? importSettings = null;
                if (File.Exists(incomingSettings))
                    importSettings = _settingsService.PrepareImport(await File.ReadAllTextAsync(incomingSettings).ConfigureAwait(false));

                var journal = new List<RestoreJournalEntry>();
                var restoredCount = 0;
                if (hasDatabase)
                {
                    using var database = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = incomingDatabase,
                        Mode = SqliteOpenMode.ReadWrite,
                        Pooling = false
                    }.ToString());
                    database.Open();
                    Data.Interceptors.SqliteConnectionInterceptor.RegisterPathKey(database);
                    using var check = database.CreateCommand();
                    check.CommandText = "PRAGMA quick_check;";
                    if (check.ExecuteScalar() is not "ok")
                        throw new InvalidDataException("The backup database failed SQLite's integrity check.");
                    using var context = new MusicDbContext(new DbContextOptionsBuilder<MusicDbContext>().UseSqlite(database).Options);
                    var applied = context.Database.GetAppliedMigrations().ToArray();
                    var known = context.Database.GetMigrations().ToArray();
                    if (applied.Length == 0 || !known.Take(applied.Length).SequenceEqual(applied))
                        return new RestoreResult(false, Resources.Strings.Backup_InvalidFile);

                    if (applied.Length < known.Length) await context.Database.MigrateAsync().ConfigureAwait(false);
                    if (!HasRequiredSchema(context, database))
                        return new RestoreResult(false, Resources.Strings.Backup_InvalidFile);
                    check.CommandText = "PRAGMA foreign_key_check;";
                    if (check.ExecuteScalar() is not null)
                        return new RestoreResult(false, Resources.Strings.Backup_InvalidFile);
                }

                RestoreResult? failure = null;
                await _libraryReset.RunWhileQuietAsync("restoring a backup", async () =>
                {
                    await _dispatcher.EnqueueAsync(_playback.ClearQueueAsync).ConfigureAwait(false);

                    try
                    {
                        SqliteConnection.ClearAllPools();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to clear SQLite connection pools. Restore may fail if DB is locked.");
                    }

                    // On Windows, deny database reads/writes during replacement and rollback,
                    // while allowing our own renames. An active SQLite connection makes this
                    // fail before any live files are changed.
                    using var incomingDatabaseLock = hasDatabase
                        ? new FileStream(incomingDatabase, FileMode.Open, FileAccess.Read, FileShare.Delete)
                        : null;
                    using var existingDatabaseLock = incomingDatabaseLock is not null && File.Exists(existingDatabase)
                        ? new FileStream(existingDatabase, FileMode.Open, FileAccess.Read, FileShare.Delete)
                        : null;

                    Action? rollbackSettings = null;
                    try
                    {
                        if (incomingDatabaseLock is not null)
                        {
                            foreach (var existingJournal in ProfilePaths.DatabaseSidecars(existingDatabase))
                            {
                                if (!File.Exists(existingJournal)) continue;

                                var savedJournal = Path.Combine(rollbackPath, Path.GetFileName(existingJournal));
                                File.Move(existingJournal, savedJournal);
                                journal.Add(new RestoreJournalEntry(existingJournal, savedJournal));
                            }
                        }

                        foreach (var (incomingItem, destinationItem) in items)
                        {
                            string? originalItem = null;

                            if (EntryExists(destinationItem))
                            {
                                originalItem = Path.Combine(rollbackPath, Path.GetFileName(destinationItem));
                                MoveEntry(destinationItem, originalItem);
                            }

                            journal.Add(new RestoreJournalEntry(destinationItem, originalItem));
                            MoveEntry(incomingItem, destinationItem);
                            restoredCount++;
                        }

                        if (importSettings is not null)
                        {
                            var priorSettings = _settingsService.PrepareRollback();
                            File.WriteAllText(Path.Combine(rollbackPath, SettingsFileName), priorSettings.Snapshot);
                            rollbackSettings = priorSettings.Restore;
                            importSettings();
                            restoredCount++;
                        }
                    }
                    catch (Exception restoreException)
                    {
                        var rollbackErrors = RollbackRestore(journal, rollbackSettings);
                        if (rollbackErrors.Count > 0)
                        {
                            preserveTransaction = true;
                            var rollbackMessage = string.Format(Resources.Strings.Backup_IncompleteRestore, transactionPath);
                            _logger.LogCritical(
                                restoreException,
                                "{Message} Rollback errors: {RollbackErrors}",
                                rollbackMessage,
                                string.Join(" | ", rollbackErrors.Select(error => error.Message)));
                            failure = new RestoreResult(false, rollbackMessage);
                            return;
                        }

                        _logger.LogError(restoreException, "Restore failed; all replaced items were rolled back.");
                        failure = new RestoreResult(false);
                    }
                }).ConfigureAwait(false);
                if (failure is not null) return failure;

                _logger.LogInformation("Restore completed successfully. {Count} items restored.", restoredCount);
                return new RestoreResult(true);
            }
            finally
            {
                if (!preserveTransaction && Directory.Exists(transactionPath))
                {
                    try
                    {
                        Directory.Delete(transactionPath, true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to clean up restore transaction directory {Path}", transactionPath);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to restore backup from {Path}", backupFilePath);
            return new RestoreResult(false);
        }
    }

    private static bool HasRequiredSchema(MusicDbContext context, SqliteConnection database)
    {
        using var command = database.CreateCommand();
        command.CommandText = """
            SELECT i.name FROM sqlite_schema AS t, pragma_index_list(t.name) AS i
            WHERE t.type = 'table' AND i."unique" = 1
            """;
        var uniqueIndexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = command.ExecuteReader())
            while (reader.Read()) uniqueIndexes.Add(reader.GetString(0));

        command.CommandText = """
            SELECT c.name FROM sqlite_schema AS t, pragma_table_xinfo(t.name) AS c
            WHERE t.type = 'table' AND t.name = $table COLLATE NOCASE
            """;
        var name = command.Parameters.Add("$table", SqliteType.Text);
        foreach (var table in context.Model.GetRelationalModel().Tables)
        {
            if (table.Indexes.Any(index => index.IsUnique && !uniqueIndexes.Contains(index.Name))) return false;
            name.Value = table.Name;
            using var reader = command.ExecuteReader();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) columns.Add(reader.GetString(0));
            if (!table.Columns.All(column => columns.Contains(column.Name))) return false;
        }
        return true;
    }

    private List<Exception> RollbackRestore(List<RestoreJournalEntry> journal, Action? rollbackSettings)
    {
        var errors = new List<Exception>();
        try
        {
            rollbackSettings?.Invoke();
        }
        catch (Exception ex)
        {
            errors.Add(ex);
            _logger.LogError(ex, "Failed to roll back settings.");
        }

        foreach (var entry in journal.AsEnumerable().Reverse())
        {
            try
            {
                if (EntryExists(entry.DestinationPath))
                {
                    DeleteEntry(entry.DestinationPath);
                }

                if (entry.OriginalPath is not null && EntryExists(entry.OriginalPath))
                {
                    MoveEntry(entry.OriginalPath, entry.DestinationPath);
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex);
                _logger.LogError(ex, "Failed to roll back restored item {Path}", entry.DestinationPath);
            }
        }

        return errors;
    }

    private static bool EntryExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void MoveEntry(string sourcePath, string destinationPath)
    {
        if (Directory.Exists(sourcePath))
        {
            Directory.Move(sourcePath, destinationPath);
        }
        else
        {
            File.Move(sourcePath, destinationPath);
        }
    }

    private static void DeleteEntry(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed record RestoreJournalEntry(string DestinationPath, string? OriginalPath);

    private bool IsCurrentBackup(ZipArchive archive) =>
        archive.GetEntry(ArchiveRoot + DatabaseFileName) is not null || archive.GetEntry(ArchiveRoot + SettingsFileName) is not null;

    public async Task<bool> ValidateBackupAsync(string backupFilePath)
    {
        try
        {
            await using var archive = await ZipFile.OpenAsync(backupFilePath, ZipArchiveMode.Read).ConfigureAwait(false);
            return IsCurrentBackup(archive);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Backup validation failed for {Path}", backupFilePath);
            return false;
        }
    }

    private async Task WriteArchiveAsync(string archivePath)
    {
        var staging = Directory.CreateTempSubdirectory("NagiBackupStaging_");
        try
        {
            await using var archive = await ZipFile.OpenAsync(archivePath, ZipArchiveMode.Create).ConfigureAwait(false);
            var snapshot = Path.Combine(staging.FullName, DatabaseFileName);
            await _libraryReset.RunWhileQuietAsync("backup", async () =>
            {
                var databasePath = _pathConfiguration.DatabasePath;
                // SQLite takes a consistent snapshot, including committed WAL data.
                // A checkpoint followed by a file copy can lose writes or race a writer.
                if (EntryExists(databasePath))
                    await Task.Run(() => BackupDatabase(databasePath, snapshot)).ConfigureAwait(false);

                foreach (var folder in BackupDirectories)
                {
                    if (!Directory.Exists(folder)) continue;
                    var directory = new DirectoryInfo(folder);
                    if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    await AddDirectoryAsync(archive, directory, ArchiveRoot + directory.Name, archivePath).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);

            if (File.Exists(snapshot))
                await archive.CreateEntryFromFileAsync(snapshot, ArchiveRoot + DatabaseFileName).ConfigureAwait(false);
            await using var settings = await archive.CreateEntry(ArchiveRoot + SettingsFileName).OpenAsync().ConfigureAwait(false);
            await settings.WriteAsync(System.Text.Encoding.UTF8.GetBytes(_settingsService.Export())).ConfigureAwait(false);
        }
        finally
        {
            staging.Delete(true);
        }
    }

    private static async Task AddDirectoryAsync(ZipArchive archive, DirectoryInfo directory, string prefix, string archivePath)
    {
        var empty = true;
        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0 ||
                string.Equals(item.FullName, archivePath, PathCanonicalizer.Comparison)) continue;
            empty = false;
            var name = $"{prefix}/{item.Name}";
            if (item is DirectoryInfo child)
            {
                await AddDirectoryAsync(archive, child, name, archivePath).ConfigureAwait(false);
                continue;
            }

            await using var source = new FileStream(item.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var target = await archive.CreateEntry(name).OpenAsync().ConfigureAwait(false);
            await source.CopyToAsync(target).ConfigureAwait(false);
        }
        if (empty) archive.CreateEntry($"{prefix}/");
    }

    private static void BackupDatabase(string sourcePath, string destinationPath)
    {
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Pooling = false
        }.ToString());
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
    }

}
