namespace CSM.Application.Common.Exceptions;

public sealed class SiteAssignmentManagementException : ManagementException
{
    public SiteAssignmentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}