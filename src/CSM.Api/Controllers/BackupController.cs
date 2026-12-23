using CSM.Application.Common.Backup;
using CSM.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = AppRoles.SuperAdmin)]
public sealed class BackupController : ControllerBase
{
    private const long MaxBackupSizeBytes =
        1024L * 1024 * 1024;

    private readonly IBackupService _backupService;

    public BackupController(IBackupService backupService)
    {
        _backupService = backupService;
    }

    [HttpPost("create")]
    public async Task<IActionResult> CreateBackup(
        CancellationToken cancellationToken)
    {
        var backupPath = await _backupService.CreateBackupAsync(
            cancellationToken);

        try
        {
            var fileName = Path.GetFileName(backupPath);

            var stream = new FileStream(
                backupPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                options: FileOptions.Asynchronous |
                         FileOptions.SequentialScan);

            Response.OnCompleted(() =>
            {
                TryDeleteTemporaryFile(backupPath);
                return Task.CompletedTask;
            });

            return File(
                stream,
                "application/octet-stream",
                fileName);
        }
        catch
        {
            TryDeleteTemporaryFile(backupPath);
            throw;
        }
    }

    [HttpPost("restore")]
    [RequestSizeLimit(MaxBackupSizeBytes)]
    [RequestFormLimits(
        MultipartBodyLengthLimit = MaxBackupSizeBytes)]
    public async Task<IActionResult> RestoreBackup(
        IFormFile? backupFile,
        CancellationToken cancellationToken)
    {
        if (backupFile == null ||
            backupFile.Length == 0 ||
            backupFile.Length > MaxBackupSizeBytes ||
            !string.Equals(
                Path.GetExtension(backupFile.FileName),
                ".dump",
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                message = "Select a valid PostgreSQL .dump backup file (maximum 1 GB)."
            });
        }

        var temporaryPath = Path.Combine(
            Path.GetTempPath(),
            $"CSM_Restore_{Guid.NewGuid():N}.dump");

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                options: FileOptions.Asynchronous |
                         FileOptions.SequentialScan))
            {
                await backupFile.CopyToAsync(
                    stream,
                    cancellationToken);
            }

            await _backupService.RestoreBackupAsync(
                temporaryPath,
                cancellationToken);

            return Ok(new
            {
                message = "Database restore completed successfully."
            });
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private static void TryDeleteTemporaryFile(string filePath)
    {
        try
        {
            System.IO.File.Delete(filePath);
        }
        catch (IOException)
        {
            // Cleanup is best-effort; do not mask the original result.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup is best-effort; do not mask the original result.
        }
    }
}
