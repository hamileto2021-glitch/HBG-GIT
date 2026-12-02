namespace CSM.Application.Common.Exceptions;

public sealed class MaterialManagementException : ManagementException
{
    public MaterialManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
