namespace CSM.Application.Common.Exceptions;

public sealed class BudgetManagementException : ManagementException
{
    public BudgetManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
