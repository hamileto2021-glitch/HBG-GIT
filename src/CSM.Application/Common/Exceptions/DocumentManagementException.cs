namespace CSM.Application.Common.Exceptions;

public sealed class DocumentManagementException : ManagementException
{
    public DocumentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
