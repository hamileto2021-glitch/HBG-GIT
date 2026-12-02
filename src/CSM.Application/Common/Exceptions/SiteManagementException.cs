namespace CSM.Application.Common.Exceptions;

public sealed class SiteManagementException : ManagementException
{
    public SiteManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}