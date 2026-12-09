namespace Nagi.Core.Backup;

public record BackupResult(bool Success, string? BackupFilePath, double BackupSizeMB);

public record RestoreResult(bool Success, string? ErrorMessage = null);
