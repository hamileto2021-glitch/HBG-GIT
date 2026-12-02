namespace CSM.Application.Common.Exceptions;

public sealed class ProjectManagementException : ManagementException
{
    public ProjectManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}