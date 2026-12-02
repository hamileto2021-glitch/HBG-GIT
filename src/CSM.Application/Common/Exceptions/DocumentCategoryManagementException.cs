namespace CSM.Application.Common.Exceptions;

public sealed class DocumentCategoryManagementException : ManagementException
{
    public DocumentCategoryManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
