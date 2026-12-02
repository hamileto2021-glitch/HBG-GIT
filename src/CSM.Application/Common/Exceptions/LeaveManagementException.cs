namespace CSM.Application.Common.Exceptions;

public sealed class LeaveManagementException : ManagementException
{
    public LeaveManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
