using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.Models;

/// <summary>Committed stock for a confirmed booking. Enquiry/draft rows never consume inventory.</summary>
public sealed class BookingInventoryReservation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Guid InventoryItemId { get; set; }
    [Range(1, 1000000)] public int Quantity { get; set; }
    public DateTime EventStartUtc { get; set; }
    public DateTime EventEndUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ReleasedAtUtc { get; set; }
    [MaxLength(450)] public string CreatedByUserId { get; set; } = string.Empty;
}
