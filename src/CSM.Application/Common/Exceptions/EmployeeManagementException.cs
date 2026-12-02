namespace CSM.Application.Common.Exceptions;

public sealed class EmployeeManagementException : ManagementException
{
    public EmployeeManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}