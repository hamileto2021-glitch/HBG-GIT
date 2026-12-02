namespace CSM.Application.Common.Exceptions;

public sealed class MaterialRequestManagementException : ManagementException
{
    public MaterialRequestManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
