namespace CSM.Application.Common.Exceptions;

public sealed class ExpenseManagementException : ManagementException
{
    public ExpenseManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
