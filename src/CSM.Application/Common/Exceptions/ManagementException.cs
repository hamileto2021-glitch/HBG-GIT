namespace CSM.Application.Common.Exceptions;

public enum ManagementErrorType
{
    Validation,
    NotFound,
    Forbidden,
    Conflict
}

public class ManagementException : Exception
{
    public ManagementErrorType ErrorType { get; }

    public ManagementException(
        string message,
        ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message)
    {
        ErrorType = errorType;
    }
}
