namespace CSM.Application.Common.Exceptions;

public sealed class VendorManagementException : ManagementException
{
    public VendorManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
