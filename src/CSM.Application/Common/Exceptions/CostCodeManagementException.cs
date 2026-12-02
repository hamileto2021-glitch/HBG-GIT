namespace CSM.Application.Common.Exceptions;

public sealed class CostCodeManagementException : ManagementException
{
    public CostCodeManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
