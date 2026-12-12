using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.Models;

public sealed class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Booking? Booking { get; set; }
    public decimal Amount { get; set; }
    [MaxLength(40)] public string Method { get; set; } = "Cash";
    [MaxLength(100)] public string? Reference { get; set; }
    [MaxLength(500)] public string? Notes { get; set; }
    public DateTime PaidAtUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(256)] public string? RecordedBy { get; set; }
}
