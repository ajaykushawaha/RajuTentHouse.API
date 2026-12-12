using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.Models;

/// <summary>Manual refund ledger entry. This records an approved/offline refund; it does not call a payment gateway.</summary>
public sealed class PaymentRefund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public Payment? Payment { get; set; }
    public Guid BookingId { get; set; }
    public Booking? Booking { get; set; }
    public decimal Amount { get; set; }
    [Required, MaxLength(500)] public string Reason { get; set; } = string.Empty;
    [MaxLength(40)] public string Method { get; set; } = "Cash";
    [MaxLength(120)] public string? Reference { get; set; }
    [MaxLength(256)] public string ProcessedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
