namespace CSM.Application.Common.Exceptions;

public sealed class StockMovementManagementException : ManagementException
{
    public StockMovementManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
