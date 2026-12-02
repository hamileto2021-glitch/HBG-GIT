namespace CSM.Application.Common.Exceptions;

public sealed class WorkTaskManagementException : ManagementException
{
    public WorkTaskManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}