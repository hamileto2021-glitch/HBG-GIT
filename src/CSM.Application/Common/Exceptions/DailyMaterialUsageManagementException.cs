namespace CSM.Application.Common.Exceptions;

public sealed class DailyMaterialUsageManagementException : ManagementException
{
    public DailyMaterialUsageManagementException(
        string message,
        ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
