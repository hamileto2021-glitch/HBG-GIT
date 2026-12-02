namespace CSM.Application.Common.Exceptions;

public sealed class StockTransferManagementException : ManagementException
{
    public StockTransferManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
