using CSM.Application.Projects.WorkTaskResourceAssignments.Dtos;

namespace CSM.Application.Projects.WorkTaskResourceAssignments;

public interface IWorkTaskResourceAssignmentService
{
    Task<IReadOnlyList<WorkTaskResourceAssignmentResponse>> GetByTaskAsync(
        Guid workTaskId,
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<WorkTaskResourceAssignmentResponse> CreateAsync(
        CreateWorkTaskResourceAssignmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<WorkTaskResourceAssignmentResponse> UpdateAsync(
        Guid id,
        UpdateWorkTaskResourceAssignmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default);
}
