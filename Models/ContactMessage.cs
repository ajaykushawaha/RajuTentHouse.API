using System.ComponentModel.DataAnnotations;
namespace RajuTentHouse.API.Models;
public sealed class ContactMessage { public Guid Id { get; set; } = Guid.NewGuid(); [Required, MaxLength(120)] public string Name { get; set; } = string.Empty; [Required, Phone, MaxLength(30)] public string Phone { get; set; } = string.Empty; [EmailAddress, MaxLength(254)] public string? Email { get; set; } [Required, MaxLength(1200)] public string Message { get; set; } = string.Empty; [MaxLength(30)] public string Status { get; set; } = "New"; public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow; }
