namespace CSM.Application.Common.Exceptions;

public sealed class PayrollManagementException : ManagementException
{
    public PayrollManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
