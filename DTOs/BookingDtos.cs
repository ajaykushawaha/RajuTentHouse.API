using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.DTOs;

public class CreateBookingRequest
{
    [Required, StringLength(120, MinimumLength = 2)] public string CustomerName { get; set; } = string.Empty;
    [Required, Phone, StringLength(30)] public string Phone { get; set; } = string.Empty;
    [EmailAddress, StringLength(254)] public string? Email { get; set; }
    [Required, StringLength(80)] public string EventType { get; set; } = string.Empty;
    public DateTime EventDate { get; set; }
    [Required, StringLength(250, MinimumLength = 3)] public string Venue { get; set; } = string.Empty;
    [Range(1, 100000)] public int GuestCount { get; set; }
    [StringLength(1500)] public string? Requirements { get; set; }
    [Range(typeof(decimal), "0", "99999999")] public decimal EstimatedAmount { get; set; }
}

public sealed class UpdateBookingRequest : CreateBookingRequest
{
    [Required] public string Status { get; set; } = "Pending";
    [Range(typeof(decimal), "0", "99999999")] public decimal AdvancePaid { get; set; }
}

public sealed class CreatePaymentRequest
{
    [Range(typeof(decimal), "0.01", "99999999")] public decimal Amount { get; set; }
    [Required, RegularExpression("Cash|UPI|BankTransfer|Card|Cheque")] public string Method { get; set; } = "Cash";
    [StringLength(100)] public string? Reference { get; set; }
    [StringLength(500)] public string? Notes { get; set; }
}

public sealed record BookingResponse(Guid Id, string CustomerName, string Phone, string? Email, string EventType, DateTime EventDate, string Venue, int GuestCount, string? Requirements, decimal? EstimatedAmount, decimal? AdvancePaid, decimal? BalanceDue, string Status, DateTime CreatedAtUtc);
public sealed record PaymentResponse(Guid Id, Guid BookingId, decimal Amount, string Method, string? Reference, string? Notes, DateTime PaidAtUtc, string? RecordedBy);
