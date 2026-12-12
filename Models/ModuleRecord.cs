namespace RajuTentHouse.API.Models;

/// <summary>Extensible register for operational modules while dedicated domain models are added.</summary>
public sealed class ModuleRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ModuleKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public decimal? Amount { get; set; }
    public DateTime? EventDate { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public string CreatedByUserId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
