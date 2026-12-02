namespace CSM.Application.Common.Exceptions;

public sealed class ShiftManagementException : ManagementException
{
    public ShiftManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}