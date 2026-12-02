namespace CSM.Application.Common.Exceptions;

public sealed class BudgetLineManagementException : ManagementException
{
    public BudgetLineManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
