namespace CSM.Application.Common.Exceptions;

public sealed class ReportingManagementException : ManagementException
{
    public ReportingManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
