using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.DTOs;

public sealed class CustomerUpsertRequest
{
    [Required, StringLength(120, MinimumLength = 2)]
    public string FullName { get; init; } = string.Empty;

    [Required, StringLength(30, MinimumLength = 7)]
    public string Phone { get; init; } = string.Empty;

    [EmailAddress, StringLength(254)]
    public string? Email { get; init; }

    [StringLength(350)]
    public string? Address { get; init; }

    [StringLength(1000)]
    public string? Notes { get; init; }
}

public sealed record CustomerRecordResponse(
    Guid Id,
    string FullName,
    string Phone,
    string? Email,
    string? Address,
    string? Notes,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);
