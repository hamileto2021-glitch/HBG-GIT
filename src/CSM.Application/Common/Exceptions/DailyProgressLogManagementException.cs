namespace CSM.Application.Common.Exceptions;

public sealed class DailyProgressLogManagementException : ManagementException
{
    public DailyProgressLogManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}