namespace CSM.Application.Common.Exceptions;

public sealed class GoodsReceiptManagementException : ManagementException
{
    public GoodsReceiptManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
