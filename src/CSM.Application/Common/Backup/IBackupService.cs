namespace CSM.Application.Common.Backup;

public interface IBackupService
{
    Task<string> CreateBackupAsync(
        CancellationToken cancellationToken);

    Task RestoreBackupAsync(
        string backupFilePath,
        CancellationToken cancellationToken);
}
