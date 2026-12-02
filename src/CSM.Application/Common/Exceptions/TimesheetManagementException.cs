namespace CSM.Application.Common.Exceptions;

public sealed class TimesheetManagementException : ManagementException
{
    public TimesheetManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
