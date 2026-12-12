using Microsoft.AspNetCore.Identity;

namespace RajuTentHouse.API.Models;

public sealed class AppUser : IdentityUser
{
    public AppUser() { LockoutEnabled = true; }
    public string FullName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}
