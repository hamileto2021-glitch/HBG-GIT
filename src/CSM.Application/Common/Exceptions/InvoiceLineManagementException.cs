namespace CSM.Application.Common.Exceptions;

public sealed class InvoiceLineManagementException : ManagementException
{
    public InvoiceLineManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
