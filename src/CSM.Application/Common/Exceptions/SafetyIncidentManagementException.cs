namespace CSM.Application.Common.Exceptions;

public sealed class SafetyIncidentManagementException : ManagementException
{
    public SafetyIncidentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
