using CSM.Application.Projects.Equipment.Dtos;

namespace CSM.Application.Projects.Equipment;

public interface IProjectEquipmentService
{
    Task<IReadOnlyCollection<EquipmentResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<EquipmentResponse?> GetByIdAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<EquipmentResponse> CreateAsync(
        CreateEquipmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default);
}