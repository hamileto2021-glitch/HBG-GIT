namespace CSM.Application.Common.Exceptions;

public sealed class WbsTaskManagementException : ManagementException
{
    public WbsTaskManagementException(
        string message,
        ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
