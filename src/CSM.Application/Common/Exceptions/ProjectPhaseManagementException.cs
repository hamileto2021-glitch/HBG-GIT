namespace CSM.Application.Common.Exceptions;

public sealed class ProjectPhaseManagementException : ManagementException
{
    public ProjectPhaseManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}