using System.ComponentModel.DataAnnotations;

namespace RajuTentHouse.API.DTOs;

public sealed class LoginRequest
{
    [Required, StringLength(254, MinimumLength = 3)] public string Email { get; set; } = string.Empty; // accepts email or username for backwards compatibility
    [Required, StringLength(128, MinimumLength = 10)] public string Password { get; set; } = string.Empty;
    [StringLength(20)] public string? TwoFactorCode { get; set; }
    [StringLength(32)] public string? RecoveryCode { get; set; }
    [StringLength(200)] public string? DeviceName { get; set; }
}
public sealed record LoginResponse(string Token, DateTime ExpiresAtUtc, string FullName, string Email, IList<string> Roles, string[] Permissions, bool RequiresTwoFactor = false);
public sealed class RegisterRequest
{
    [Required, StringLength(120, MinimumLength = 2)] public string FullName { get; set; } = string.Empty;
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = string.Empty;
    [Phone, StringLength(30)] public string? Phone { get; set; }
    [Required, StringLength(128, MinimumLength = 10)] public string Password { get; set; } = string.Empty;
}
public sealed class EmailRequest { [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = string.Empty; }
public sealed class ResetPasswordRequest
{
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = string.Empty;
    [Required] public string Token { get; set; } = string.Empty;
    [Required, StringLength(128, MinimumLength = 10)] public string NewPassword { get; set; } = string.Empty;
}
public sealed class ChangePasswordRequest
{
    [Required] public string CurrentPassword { get; set; } = string.Empty;
    [Required, StringLength(128, MinimumLength = 10)] public string NewPassword { get; set; } = string.Empty;
}
public sealed class CreateStaffRequest
{
    [Required, StringLength(120, MinimumLength = 2)] public string FullName { get; set; } = string.Empty;
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = string.Empty;
    [StringLength(50, MinimumLength = 3, ErrorMessage = "Username must be 3 to 50 characters.")] public string? Username { get; set; }
    [Required, MinLength(10)] public string Password { get; set; } = string.Empty;
    [Phone] public string? Phone { get; set; }
    [Required] public string Role { get; set; } = "Staff";
}
public sealed class RefreshRequest { [StringLength(200)] public string? DeviceName { get; set; } }
public sealed class AssignRolesRequest { [Required, MinLength(1)] public string[] Roles { get; set; } = []; }
public sealed class SetActiveRequest { public bool IsActive { get; set; } }
public sealed class VerifyAuthenticatorRequest { [Required] public string Code { get; set; } = string.Empty; }

public sealed class UpdateRolePermissionsRequest { public string[] Permissions { get; set; } = []; }
