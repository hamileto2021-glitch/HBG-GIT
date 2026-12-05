using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.Equipment;
using CSM.Application.Projects.Equipment.Dtos;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ProjectEquipmentService
    : IProjectEquipmentService
{
    private readonly ApplicationDbContext _db;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ProjectEquipmentService(ApplicationDbContext db, IPermissionEvaluator permissionEvaluator)
    {
        _db = db;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<EquipmentResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_View, cancellationToken);
        return await _db.ProjectEquipment
            .OrderBy(x => x.EquipmentCode)
            .Select(x => new EquipmentResponse(
                x.Id,
                x.EquipmentCode,
                x.Name,
                x.Category,
                x.Manufacturer,
                x.Model,
                x.SerialNumber,
                x.IsRented,
                x.SupplierName,
                x.PurchaseDate,
                x.NextMaintenanceDate,
                x.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<EquipmentResponse?> GetByIdAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_View, cancellationToken);
        return await _db.ProjectEquipment
            .Where(x => x.Id == id)
            .Select(x => new EquipmentResponse(
                x.Id,
                x.EquipmentCode,
                x.Name,
                x.Category,
                x.Manufacturer,
                x.Model,
                x.SerialNumber,
                x.IsRented,
                x.SupplierName,
                x.PurchaseDate,
                x.NextMaintenanceDate,
                x.IsActive))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<EquipmentResponse> CreateAsync(
        CreateEquipmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_Manage, cancellationToken);
        var equipment = new Equipment
        {
            EquipmentCode = request.EquipmentCode,
            Name = request.Name,
            Category = request.Category,
            Manufacturer = request.Manufacturer,
            Model = request.Model,
            SerialNumber = request.SerialNumber,
            IsRented = request.IsRented,
            SupplierName = request.SupplierName,
            PurchaseDate = request.PurchaseDate,
            NextMaintenanceDate = request.NextMaintenanceDate,
            IsActive = true
        };

        _db.ProjectEquipment.Add(equipment);
        await _db.SaveChangesAsync(cancellationToken);

        return new EquipmentResponse(
            equipment.Id,
            equipment.EquipmentCode,
            equipment.Name,
            equipment.Category,
            equipment.Manufacturer,
            equipment.Model,
            equipment.SerialNumber,
            equipment.IsRented,
            equipment.SupplierName,
            equipment.PurchaseDate,
            equipment.NextMaintenanceDate,
            equipment.IsActive);
    }

    public async Task DeleteAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_Manage, cancellationToken);
        var equipment = await _db.ProjectEquipment
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (equipment is null)
            return;

        _db.ProjectEquipment.Remove(equipment);
        await _db.SaveChangesAsync(cancellationToken);
    }
    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
            currentUserId,
            permission.ToString(),
            cancellationToken))
        {
            throw new ProjectManagementException(
                "You do not have permission to perform this project equipment operation.",
                ManagementErrorType.Forbidden);
        }
    }

}