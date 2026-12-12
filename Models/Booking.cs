using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.Models;

public sealed class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(120)] public string CustomerName { get; set; } = string.Empty;
    [MaxLength(30)] public string Phone { get; set; } = string.Empty;
    [MaxLength(254)] public string? Email { get; set; }
    [MaxLength(80)] public string EventType { get; set; } = string.Empty;
    public DateTime EventDate { get; set; }
    [MaxLength(250)] public string Venue { get; set; } = string.Empty;
    public int GuestCount { get; set; }
    [MaxLength(1500)] public string? Requirements { get; set; }
    public decimal EstimatedAmount { get; set; }
    public decimal AdvancePaid { get; set; }
    [MaxLength(30)] public string Status { get; set; } = "Pending";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    // Detailed workflow state is kept separate from the legacy Status field for compatibility.
    [MaxLength(30)] public string EnquiryState { get; set; } = "New";
    [MaxLength(30)] public string EventState { get; set; } = "Scheduled";
    public bool StaffingChecked { get; set; }
    public bool LogisticsChecked { get; set; }
    public bool AvailabilityChecked { get; set; }
    public DateTime? AvailabilityCheckedAtUtc { get; set; }
    [MaxLength(450)] public string? ConfirmedByUserId { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public List<Payment> Payments { get; set; } = new();
    public decimal BalanceDue => EstimatedAmount - AdvancePaid;
}
