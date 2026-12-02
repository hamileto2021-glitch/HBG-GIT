namespace CSM.Application.Common.Exceptions;

public sealed class InvoiceManagementException : ManagementException
{
    public InvoiceManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
