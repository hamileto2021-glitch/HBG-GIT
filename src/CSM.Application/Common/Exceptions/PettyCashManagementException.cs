namespace CSM.Application.Common.Exceptions;

public sealed class PettyCashManagementException : ManagementException
{
    public PettyCashManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}