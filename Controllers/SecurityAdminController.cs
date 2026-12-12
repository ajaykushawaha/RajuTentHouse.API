using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.DTOs;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Route("api/security"), Authorize]
public sealed class SecurityAdminController(UserManager<AppUser> users, RoleManager<IdentityRole> roles, AppDbContext db) : ControllerBase
{
    [HttpGet("permissions")]
    [RequirePermission("Users.View")]
    public async Task<IActionResult> GetPermissions()
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in await roles.Roles.ToListAsync())
        {
            if (role.Name is "Admin" or "Owner") { result[role.Name] = PermissionCatalog.All; continue; }
            result[role.Name ?? string.Empty] = (await roles.GetClaimsAsync(role)).Where(c => c.Type == PermissionCatalog.ClaimType).Select(c => c.Value).ToArray();
        }
        return Ok(new { permissions = PermissionCatalog.All, roles = result });
    }

    [HttpPut("roles/{roleName}/permissions")]
    [RequirePermission("Users.AssignRoles")]
    public async Task<IActionResult> UpdateRolePermissions(string roleName, UpdateRolePermissionsRequest request, CancellationToken ct)
    {
        var role = await roles.FindByNameAsync(roleName);
        if (role is null) return NotFound(new { message = "Role not found." });
        if (role.Name is "Admin" or "Owner") return Forbid();
        var requested = request.Permissions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var invalid = requested.Where(p => !PermissionCatalog.All.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (invalid.Length > 0) return BadRequest(new { message = "One or more permissions are not recognized.", invalid });
        var existing = (await roles.GetClaimsAsync(role)).Where(c => c.Type == PermissionCatalog.ClaimType).ToArray();
        foreach (var claim in existing) { var remove = await roles.RemoveClaimAsync(role, claim); if (!remove.Succeeded) return BadRequest(new { errors = remove.Errors.Select(e => e.Description) }); }
        foreach (var permission in requested) { var add = await roles.AddClaimAsync(role, new Claim(PermissionCatalog.ClaimType, permission)); if (!add.Succeeded) return BadRequest(new { errors = add.Errors.Select(e => e.Description) }); }
        var affectedUsers = await users.GetUsersInRoleAsync(role.Name!);
        foreach (var user in affectedUsers)
        {
            await users.UpdateSecurityStampAsync(user);
            var sessions = await db.RefreshSessions.Where(x => x.UserId == user.Id && x.RevokedAtUtc == null).ToListAsync(ct);
            foreach (var session in sessions) session.RevokedAtUtc = DateTime.UtcNow;
        }
        var auditDetails = $"changed_by={User.FindFirstValue(ClaimTypes.NameIdentifier)}; role={role.Name}; permissions={string.Join(',', requested)}";
        var userAgent = Request.Headers["User-Agent"].ToString();
        db.SecurityEvents.Add(new SecurityEvent { EventType = "security.role_permissions_changed", Succeeded = true, IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = userAgent[..Math.Min(userAgent.Length, 512)], Details = auditDetails[..Math.Min(auditDetails.Length, 1000)] });
        await db.SaveChangesAsync(ct);
        return Ok(new { role = role.Name, permissions = requested, affectedUsers = affectedUsers.Count, message = "Permissions updated. Sessions for users in this role were revoked." });
    }

    [HttpGet("users")]
    [RequirePermission("Users.View")]
    public async Task<IActionResult> GetUsers([FromQuery] string? search, CancellationToken ct)
    {
        var query = users.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.FullName.Contains(term) || (x.Email != null && x.Email.Contains(term)) || (x.UserName != null && x.UserName.Contains(term)));
        }
        var found = await query.OrderBy(x => x.FullName).Take(250).ToListAsync(ct);
        var result = new List<object>();
        foreach (var user in found)
            result.Add(new { user.Id, user.FullName, user.UserName, user.Email, user.PhoneNumber, user.IsActive, user.EmailConfirmed, user.TwoFactorEnabled, Roles = await users.GetRolesAsync(user), LockoutEnd = user.LockoutEnd });
        return Ok(result);
    }

    [HttpGet("roles")]
    [RequirePermission("Users.View")]
    public async Task<IActionResult> GetRoles(CancellationToken ct) => Ok(await roles.Roles.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(ct));

    [HttpPut("users/{id}/roles")]
    [RequirePermission("Users.AssignRoles")]
    public async Task<IActionResult> AssignRoles(string id, AssignRolesRequest request)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId == id) return BadRequest(new { message = "You cannot change your own roles." });
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound(new { message = "User not found." });
        if (await users.IsInRoleAsync(user, "Admin") || await users.IsInRoleAsync(user, "Owner")) return Forbid();
        var requested = request.Roles.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requested.Length == 0) return BadRequest(new { message = "Assign at least one role." });
        // Admin/Owner are intentionally excluded from ordinary role assignment. Provision owner access out-of-band.
        if (requested.Any(x => x.Equals("Admin", StringComparison.OrdinalIgnoreCase) || x.Equals("Owner", StringComparison.OrdinalIgnoreCase)))
            return Forbid();
        foreach (var role in requested)
            if (!await roles.RoleExistsAsync(role)) return BadRequest(new { message = $"Unknown role: {role}" });
        var current = await users.GetRolesAsync(user);
        var remove = await users.RemoveFromRolesAsync(user, current.Where(x => !requested.Contains(x, StringComparer.OrdinalIgnoreCase)));
        if (!remove.Succeeded) return BadRequest(new { errors = remove.Errors.Select(x => x.Description) });
        var add = await users.AddToRolesAsync(user, requested.Where(x => !current.Contains(x, StringComparer.OrdinalIgnoreCase)));
        if (!add.Succeeded) return BadRequest(new { errors = add.Errors.Select(x => x.Description) });
        await users.UpdateSecurityStampAsync(user);
        var sessions = await db.RefreshSessions.Where(x => x.UserId == user.Id && x.RevokedAtUtc == null).ToListAsync();
        foreach (var session in sessions) session.RevokedAtUtc = DateTime.UtcNow;
        db.SecurityEvents.Add(new SecurityEvent { UserId = user.Id, EventType = "security.roles_changed", Succeeded = true, IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers["User-Agent"].ToString(), Details = $"changed_by={actorId}; roles={string.Join(',', requested)}" });
        await db.SaveChangesAsync();
        return Ok(new { user.Id, Roles = await users.GetRolesAsync(user), message = "Roles updated. Existing sessions were revoked." });
    }

    [HttpPatch("users/{id}/active")]
    [RequirePermission("Users.Deactivate")]
    public async Task<IActionResult> SetActive(string id, SetActiveRequest request)
    {
        if (id == User.FindFirstValue(ClaimTypes.NameIdentifier)) return BadRequest(new { message = "You cannot deactivate your own account." });
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (!request.IsActive && (await users.IsInRoleAsync(user, "Admin") || await users.IsInRoleAsync(user, "Owner"))) return BadRequest(new { message = "Use the trusted owner provisioning process to manage owner accounts." });
        user.IsActive = request.IsActive;
        var update = await users.UpdateAsync(user);
        if (!update.Succeeded) return BadRequest(new { errors = update.Errors.Select(x => x.Description) });
        await users.UpdateSecurityStampAsync(user);
        var sessions = await db.RefreshSessions.Where(x => x.UserId == user.Id && x.RevokedAtUtc == null).ToListAsync();
        foreach (var session in sessions) session.RevokedAtUtc = DateTime.UtcNow;
        db.SecurityEvents.Add(new SecurityEvent { UserId = user.Id, EventType = request.IsActive ? "security.account_activated" : "security.account_deactivated", Succeeded = true, IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers["User-Agent"].ToString(), Details = $"changed_by={User.FindFirstValue(ClaimTypes.NameIdentifier)}" });
        await db.SaveChangesAsync();
        return Ok(new { user.Id, user.IsActive });
    }

    [HttpGet("audit-events")]
    [RequirePermission("Audit.View")]
    public async Task<IActionResult> AuditEvents([FromQuery] string? eventType, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.SecurityEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(eventType)) query = query.Where(x => x.EventType.Contains(eventType.Trim()));
        var total = await query.CountAsync(ct);
        var events = await query.OrderByDescending(x => x.CreatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { items = events, total, page, pageSize });
    }

    [HttpGet("sessions/{userId}")]
    [RequirePermission("Users.View")]
    public async Task<IActionResult> UserSessions(string userId, CancellationToken ct)
    {
        var items = await db.RefreshSessions.AsNoTracking().Where(x => x.UserId == userId).OrderByDescending(x => x.CreatedAtUtc)
            .Select(x => new { x.Id, x.DeviceName, x.IpAddress, x.UserAgent, x.CreatedAtUtc, x.ExpiresAtUtc, x.RevokedAtUtc, Active = x.RevokedAtUtc == null && x.ExpiresAtUtc > DateTime.UtcNow }).ToListAsync(ct);
        return Ok(items);
    }

    [HttpDelete("sessions/{id:guid}")]
    [RequirePermission("Users.Deactivate")]
    public async Task<IActionResult> RevokeUserSession(Guid id, CancellationToken ct)
    {
        var session = await db.RefreshSessions.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (session is null) return NotFound();
        session.RevokedAtUtc = DateTime.UtcNow;
        db.SecurityEvents.Add(new SecurityEvent { UserId = session.UserId, EventType = "security.admin_session_revoked", Succeeded = true, IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), Details = $"revoked_by={User.FindFirstValue(ClaimTypes.NameIdentifier)}; session={id}" });
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
