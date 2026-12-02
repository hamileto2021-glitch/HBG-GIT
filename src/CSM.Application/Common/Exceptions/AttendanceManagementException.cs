namespace CSM.Application.Common.Exceptions;

public sealed class AttendanceManagementException : ManagementException
{
    public AttendanceManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}