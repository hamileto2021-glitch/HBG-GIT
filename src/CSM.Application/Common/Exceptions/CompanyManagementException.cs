namespace CSM.Application.Common.Exceptions;

public sealed class CompanyManagementException : ManagementException
{
    public CompanyManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}