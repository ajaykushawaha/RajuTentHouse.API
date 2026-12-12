using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
namespace RajuTentHouse.API.Models;
public sealed class InventoryItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required, MaxLength(120)] public string Name { get; set; } = string.Empty;
    [Required, MaxLength(80)] public string Category { get; set; } = "Tent & Canopy";
    [MaxLength(60)] public string? Sku { get; set; }
    [Range(0, 1000000)] public int QuantityTotal { get; set; }
    [Range(0, 1000000)] public int QuantityDamaged { get; set; }
    [Range(typeof(decimal), "0", "99999999")] public decimal RentalPrice { get; set; }
    [Range(typeof(decimal), "0", "999999999")] public decimal PurchaseCost { get; set; }
    [Range(typeof(decimal), "0", "999999999")] public decimal SecurityDeposit { get; set; }
    [Range(0, 1000000)] public int MinimumStockLevel { get; set; }
    [MaxLength(24)] public string Unit { get; set; } = "piece";
    [MaxLength(80)] public string Condition { get; set; } = "Good";
    [MaxLength(120)] public string? StorageLocation { get; set; }
    [MaxLength(500)] public string? ImageUrl { get; set; }
    [MaxLength(1000)] public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ArchivedAtUtc { get; set; }
    [NotMapped] public int UsableQuantity => Math.Max(0, QuantityTotal - QuantityDamaged);
    [NotMapped] public bool IsLowStock => IsActive && UsableQuantity <= MinimumStockLevel;
}
