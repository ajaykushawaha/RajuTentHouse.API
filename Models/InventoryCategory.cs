using System.ComponentModel.DataAnnotations;
namespace RajuTentHouse.API.Models;
public sealed class InventoryCategory { public Guid Id { get; set; } = Guid.NewGuid(); [Required,MaxLength(80)] public string Name { get; set; } = string.Empty; [MaxLength(500)] public string? Description { get; set; } [MaxLength(80)] public string? ParentCategory { get; set; } public bool IsActive { get; set; } = true; public bool IsSystem { get; set; } public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow; public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow; }
