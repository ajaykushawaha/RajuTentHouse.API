using System.ComponentModel.DataAnnotations;
namespace RajuTentHouse.API.Models;

public sealed class Customer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required, MaxLength(120)] public string FullName { get; set; } = string.Empty;
    [Required, MaxLength(30)] public string Phone { get; set; } = string.Empty;
    [Required, MaxLength(30)] public string NormalizedPhone { get; set; } = string.Empty;
    [EmailAddress, MaxLength(254)] public string? Email { get; set; }
    [MaxLength(254)] public string? NormalizedEmail { get; set; }
    [MaxLength(350)] public string? Address { get; set; }
    [MaxLength(1000)] public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
