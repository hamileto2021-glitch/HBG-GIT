namespace CSM.Application.Common.Exceptions;

public sealed class StockIssueManagementException : ManagementException
{
    public StockIssueManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
