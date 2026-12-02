namespace CSM.Application.Common.Exceptions;

public sealed class StockReturnManagementException : ManagementException
{
    public StockReturnManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
