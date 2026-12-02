namespace CSM.Application.Common.Exceptions;

public sealed class PaymentManagementException : ManagementException
{
    public PaymentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
