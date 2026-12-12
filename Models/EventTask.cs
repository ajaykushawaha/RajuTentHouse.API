using System.ComponentModel.DataAnnotations;
namespace RajuTentHouse.API.Models;
public sealed class EventTask { public Guid Id { get; set; } = Guid.NewGuid(); public Guid BookingId { get; set; } public Booking? Booking { get; set; } [Required, MaxLength(160)] public string Title { get; set; } = string.Empty; [MaxLength(500)] public string? Notes { get; set; } [MaxLength(120)] public string? AssignedTo { get; set; } public DateTime? DueAt { get; set; } public bool IsCompleted { get; set; } public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow; }
