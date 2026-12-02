namespace CSM.Application.Common.Exceptions;

public sealed class PermitManagementException : ManagementException
{
    public PermitManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
