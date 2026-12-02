namespace CSM.Application.Common.Exceptions;

public sealed class StockAdjustmentManagementException
    : ManagementException
{
    public StockAdjustmentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
