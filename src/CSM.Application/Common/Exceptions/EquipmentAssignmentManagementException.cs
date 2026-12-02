namespace CSM.Application.Common.Exceptions;

public sealed class EquipmentAssignmentManagementException : ManagementException
{
    public EquipmentAssignmentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
