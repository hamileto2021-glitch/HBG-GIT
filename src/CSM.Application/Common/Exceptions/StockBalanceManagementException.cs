namespace CSM.Application.Common.Exceptions;

public sealed class StockBalanceManagementException
    : ManagementException
{
    public StockBalanceManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
