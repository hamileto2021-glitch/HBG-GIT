using CSM.Web.Models.Projects.WorkTaskResourceAssignments;

namespace CSM.Web.Services;

public interface IWorkTaskResourceAssignmentService
{
    Task<List<WorkTaskResourceAssignmentResponse>> GetByTaskAsync(Guid workTaskId);

    Task<Guid> CreateAsync(CreateWorkTaskResourceAssignmentRequest request);

    Task UpdateAsync(Guid id, UpdateWorkTaskResourceAssignmentRequest request);

    Task DeleteAsync(Guid id);
}
