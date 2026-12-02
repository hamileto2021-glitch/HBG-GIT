namespace CSM.Application.Common.Exceptions;

public sealed class PurchaseOrderManagementException : ManagementException
{
    public PurchaseOrderManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
