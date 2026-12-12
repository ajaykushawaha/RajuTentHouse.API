namespace RajuTentHouse.API.Models;

/// <summary>Security-relevant events; never store passwords or raw reset/refresh tokens here.</summary>
public sealed class SecurityEvent
{
    public long Id { get; set; }
    public string? UserId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? Identifier { get; set; }
    public bool Succeeded { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? Details { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
