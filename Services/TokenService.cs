using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Services;

public sealed class TokenService(IConfiguration configuration, UserManager<AppUser> userManager, RoleManager<IdentityRole> roleManager)
{
    public async Task<(string Token, DateTime Expires)> CreateAsync(AppUser user, Guid sessionId)
    {
        var secret = configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
        if (Encoding.UTF8.GetByteCount(secret) < 32) throw new InvalidOperationException("Jwt:Key must be at least 32 bytes.");
        var issuer = configuration["Jwt:Issuer"] ?? "RajuTentHouse.API";
        var audience = configuration["Jwt:Audience"] ?? "RajuTentHouse.Client";
        var expires = DateTime.UtcNow.AddMinutes(configuration.GetValue<int?>("Jwt:ExpiresMinutes") ?? 15);
        var roles = await userManager.GetRolesAsync(user);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id), new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new(ClaimTypes.NameIdentifier, user.Id), new(ClaimTypes.Name, user.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()), new("sid", sessionId.ToString()), new("security_stamp", await userManager.GetSecurityStampAsync(user))
        };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange((await GetPermissionsAsync(roles)).Select(permission => new Claim(PermissionCatalog.ClaimType, permission)));
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(issuer, audience, claims, expires: expires, signingCredentials: credentials);
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public async Task<string[]> GetPermissionsAsync(IEnumerable<string> roles)
    {
        var roleNames = roles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (roleNames.Any(x => x.Equals("Admin", StringComparison.OrdinalIgnoreCase) || x.Equals("Owner", StringComparison.OrdinalIgnoreCase))) return PermissionCatalog.All;
        var permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in roleNames)
        {
            var role = await roleManager.FindByNameAsync(name);
            if (role is null) continue;
            foreach (var claim in await roleManager.GetClaimsAsync(role))
                if (claim.Type == PermissionCatalog.ClaimType && PermissionCatalog.All.Contains(claim.Value, StringComparer.OrdinalIgnoreCase)) permissions.Add(claim.Value);
        }
        return permissions.ToArray();
    }

    public static string CreateRefreshSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    public static string HashRefreshSecret(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    public int RefreshTokenDays => Math.Clamp(configuration.GetValue<int?>("Jwt:RefreshTokenDays") ?? 7, 1, 30);
    public int AbsoluteSessionDays => Math.Clamp(configuration.GetValue<int?>("Jwt:AbsoluteSessionDays") ?? 30, 1, 90);
    public int IdleSessionMinutes => Math.Clamp(configuration.GetValue<int?>("Jwt:IdleSessionMinutes") ?? 60, 5, 1440);
    public DateTime RefreshExpiryUtc => DateTime.UtcNow.AddDays(RefreshTokenDays);
    public DateTime AbsoluteExpiryUtc => DateTime.UtcNow.AddDays(AbsoluteSessionDays);
}
