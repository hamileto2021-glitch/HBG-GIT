namespace CSM.Application.Common.Exceptions;

public sealed class EquipmentMaintenanceManagementException : ManagementException
{
    public EquipmentMaintenanceManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
