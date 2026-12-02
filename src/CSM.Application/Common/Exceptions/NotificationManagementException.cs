namespace CSM.Application.Common.Exceptions;

public sealed class NotificationManagementException : ManagementException
{
    public NotificationManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
