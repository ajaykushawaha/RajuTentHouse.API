using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.DTOs;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;
using RajuTentHouse.API.Services;

namespace RajuTentHouse.API.Controllers;

[ApiController, Route("api/auth")]
public sealed class AuthController(
    UserManager<AppUser> users, SignInManager<AppUser> signIn, RoleManager<IdentityRole> roles,
    TokenService tokens, IEmailSender email, IConfiguration configuration, ILogger<AuthController> logger,
    AppDbContext db) : ControllerBase
{
    private const string RefreshCookie = "rth_refresh";
    private const string CsrfCookie = "rth_csrf";

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        if (await users.FindByEmailAsync(normalizedEmail) is not null) return Accepted(new { message = "If this address can be registered, verification instructions will be sent." });
        if (!await roles.RoleExistsAsync("Customer")) await roles.CreateAsync(new IdentityRole("Customer"));
        var user = new AppUser { UserName = normalizedEmail, Email = normalizedEmail, FullName = request.FullName.Trim(), PhoneNumber = request.Phone?.Trim(), IsActive = true, EmailConfirmed = false };
        var created = await users.CreateAsync(user, request.Password);
        if (!created.Succeeded) return BadRequest(new { message = "Please correct the registration details.", errors = created.Errors.Select(x => x.Description) });
        var addedRole = await users.AddToRoleAsync(user, "Customer");
        if (!addedRole.Succeeded) { await users.DeleteAsync(user); return StatusCode(500, new { message = "Could not complete account registration." }); }
        try
        {
            var rawToken = await users.GenerateEmailConfirmationTokenAsync(user);
            var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(rawToken));
            var url = QueryHelpers.AddQueryString(configuration["Client:BaseUrl"]?.TrimEnd('/') + "/verify-email", new Dictionary<string, string?> { ["email"] = normalizedEmail, ["token"] = token });
            //await email.SendAsync(normalizedEmail, "Verify your Raju Tent House account", $"<p>Hello {HtmlEncoder.Default.Encode(user.FullName)},</p><p>Verify your email to activate your account:</p><p><a href=\"{HtmlEncoder.Default.Encode(url)}\">Verify email address</a></p>", ct);
        }
        catch (Exception ex) { logger.LogError(ex, "Registration email could not be sent."); await users.DeleteAsync(user); return Accepted(new { message = "If this address can be registered, verification instructions will be sent." }); }
        await RecordSecurityEvent(user.Id, "account.registered", true, normalizedEmail);
        return Accepted(new { message = "Account created. Check your email for the verification link." });
    }

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null) return BadRequest(new { message = "The verification link is invalid or expired." });
        string rawToken;
        try { rawToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token)); }
        catch { return BadRequest(new { message = "The verification link is invalid or expired." }); }
        var result = await users.ConfirmEmailAsync(user, rawToken);
        await RecordSecurityEvent(user.Id, "account.email_verified", result.Succeeded, user.Email);
        if (!result.Succeeded) return BadRequest(new { message = "The verification link is invalid or expired." });
        return Ok(new { message = "Email verified. You can now sign in if your account has application access." });
    }

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("resend-verification")]
    public async Task<IActionResult> ResendVerification(EmailRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is not null && !user.EmailConfirmed)
        {
            var raw = await users.GenerateEmailConfirmationTokenAsync(user);
            var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(raw));
            var url = QueryHelpers.AddQueryString(configuration["Client:BaseUrl"]?.TrimEnd('/') + "/verify-email", new Dictionary<string, string?> { ["email"] = user.Email, ["token"] = token });
            try { await email.SendAsync(user.Email!, "Verify your Raju Tent House account", $"<p><a href=\"{HtmlEncoder.Default.Encode(url)}\">Verify email address</a></p>", ct); }
            catch (Exception ex) { logger.LogError(ex, "Verification email failed"); }
        }
        return Ok(new { message = "If the account exists and needs verification, a new link has been sent." });
    }

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("login")]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        var identifier = request.Email.Trim();
        var user = identifier.Contains('@') ? await users.FindByEmailAsync(identifier) : await users.FindByNameAsync(identifier);
        if (user is null)
        {
            await RecordSecurityEvent(null, "auth.login_failed", false, identifier);
            return Unauthorized(new { message = "Invalid username or password." });
        }
        if (!user.IsActive)
        {
            await RecordSecurityEvent(user.Id, "auth.login_inactive", false, identifier);
            return Unauthorized(new { message = "Invalid username or password, or the account is not eligible to sign in." });
        }
        var passwordCheck = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (passwordCheck.IsLockedOut)
        {
            await RevokeAllSessions(user.Id, "auth.account_locked_revoked_sessions", ct);
            await RecordSecurityEvent(user.Id, "auth.account_locked", false, identifier);
            return Unauthorized(new { message = "Invalid username or password, or the account is temporarily unavailable." });
        }
        if (passwordCheck.IsNotAllowed || !user.EmailConfirmed)
        {
            await RecordSecurityEvent(user.Id, "auth.login_not_allowed", false, identifier);
            return Unauthorized(new { message = "Invalid username or password, or the account is not eligible to sign in." });
        }
        if (!passwordCheck.Succeeded && !passwordCheck.RequiresTwoFactor)
        {
            await RecordSecurityEvent(user.Id, "auth.login_failed", false, identifier);
            return Unauthorized(new { message = "Invalid username or password." });
        }
        if (passwordCheck.RequiresTwoFactor || await users.GetTwoFactorEnabledAsync(user))
        {
            var validSecondFactor = false;
            if (!string.IsNullOrWhiteSpace(request.TwoFactorCode))
                validSecondFactor = await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, request.TwoFactorCode.Replace(" ", "").Replace("-", ""));
            if (!validSecondFactor && !string.IsNullOrWhiteSpace(request.RecoveryCode))
            {
                var recovery = await users.RedeemTwoFactorRecoveryCodeAsync(user, request.RecoveryCode.Replace(" ", ""));
                validSecondFactor = recovery.Succeeded;
            }
            if (!validSecondFactor)
            {
                await users.AccessFailedAsync(user);
                if (await users.IsLockedOutAsync(user)) { await RevokeAllSessions(user.Id, "auth.account_locked_revoked_sessions", ct); await RecordSecurityEvent(user.Id, "auth.account_locked", false, identifier); }
                await RecordSecurityEvent(user.Id, "auth.two_factor_failed", false, identifier);
                return Unauthorized(new { requiresTwoFactor = true, message = "Enter a valid authenticator or recovery code." });
            }
            await users.ResetAccessFailedCountAsync(user);
        }
        if (!user.IsActive) return Unauthorized(new { message = "Invalid username or password, or the account is not eligible to sign in." });
        var response = await IssueSession(user, request.DeviceName, ct);
        await RecordSecurityEvent(user.Id, "auth.login_succeeded", true, identifier);
        return Ok(response);
    }

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("refresh")]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken ct)
    {
        if (!Request.Cookies.TryGetValue(RefreshCookie, out var raw) || string.IsNullOrWhiteSpace(raw)) return Unauthorized(new { message = "Refresh session is missing. Please sign in again." });
        var hash = TokenService.HashRefreshSecret(raw);
        var session = await db.RefreshSessions.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (session is null || !session.IsActive)
        {
            // A revoked token that has already been rotated may be a concurrent request from another tab.
            // Do not revoke the entire account session family just because an older browser request arrived late.
            var wasRotated = session is not null && session.RevokedAtUtc is not null && session.ReplacedByTokenHash is not null;
            var recentlyRotated = wasRotated && session!.RevokedAtUtc!.Value >= DateTime.UtcNow.AddSeconds(-30) && session.AbsoluteExpiresAtUtc > DateTime.UtcNow;
            // Revoke all sessions only for probable reuse of a previously rotated token, not for
            // an ordinary expired token or a session explicitly revoked by logout.
            if (wasRotated && !recentlyRotated)
                await RevokeAllSessions(session!.UserId, "refresh.reuse_detected", ct);
            if (!recentlyRotated) ClearRefreshCookie();
            await RecordSecurityEvent(session?.UserId, "auth.refresh_rejected", false, recentlyRotated ? "concurrent-rotation" : wasRotated ? "rotated-token-reuse" : "expired-or-revoked");
            if (recentlyRotated) return Conflict(new { message = "A concurrent refresh was detected. Retry with the latest session cookie." });
            return Unauthorized(new { message = "Refresh session expired or revoked. Please sign in again." });
        }
        var now = DateTime.UtcNow;
        if (session.AbsoluteExpiresAtUtc <= now || session.LastUsedAtUtc <= now.AddMinutes(-tokens.IdleSessionMinutes))
        {
            session.RevokedAtUtc = now;
            await db.SaveChangesAsync(ct);
            ClearRefreshCookie();
            await RecordSecurityEvent(session.UserId, session.AbsoluteExpiresAtUtc <= now ? "auth.session_absolute_expired" : "auth.session_idle_expired", true, null);
            return Unauthorized(new { message = "Your session expired. Please sign in again." });
        }
        var user = await users.FindByIdAsync(session.UserId);
        if (user is null || !user.IsActive || !user.EmailConfirmed)
        {
            session.RevokedAtUtc = DateTime.UtcNow; await db.SaveChangesAsync(ct); ClearRefreshCookie();
            return Unauthorized(new { message = "Account is unavailable. Please sign in again." });
        }
        session.RevokedAtUtc = now;
        var secret = TokenService.CreateRefreshSecret();
        var newHash = TokenService.HashRefreshSecret(secret);
        session.ReplacedByTokenHash = newHash;
        var newExpiry = MinDate(now.AddDays(tokens.RefreshTokenDays), session.AbsoluteExpiresAtUtc);
        var nextSession = NewSession(user.Id, secret, request.DeviceName ?? session.DeviceName, session.FamilyId, session.AbsoluteExpiresAtUtc, newExpiry);
        db.RefreshSessions.Add(nextSession);
        await db.SaveChangesAsync(ct);
        SetRefreshCookie(secret, newExpiry);
        var (access, expires) = await tokens.CreateAsync(user, nextSession.Id);
        await RecordSecurityEvent(user.Id, "auth.refresh_succeeded", true, null);
        var roles = await users.GetRolesAsync(user);
        return Ok(new LoginResponse(access, expires, user.FullName, user.Email ?? string.Empty, roles, await tokens.GetPermissionsAsync(roles)));
    }

    [AllowAnonymous, HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (Request.Cookies.TryGetValue(RefreshCookie, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            var hash = TokenService.HashRefreshSecret(raw);
            var session = await db.RefreshSessions.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
            if (session is not null) userId ??= session.UserId;
            if (session is not null && session.RevokedAtUtc is null) session.RevokedAtUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        ClearRefreshCookie();
        await RecordSecurityEvent(userId, "auth.logout", true, null);
        return NoContent();
    }

    [Authorize, HttpPost("logout-all")]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        await RevokeAllSessions(userId, "auth.logout_all", ct);
        var user = await users.FindByIdAsync(userId);
        if (user is not null) await users.UpdateSecurityStampAsync(user);
        ClearRefreshCookie();
        await RecordSecurityEvent(userId, "auth.logout_all", true, null);
        return NoContent();
    }

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(EmailRequest request, CancellationToken ct)
    {
        var generic = new { message = "If an eligible account exists, password reset instructions will be sent to its email address." };
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null || !user.IsActive || !user.EmailConfirmed) { await RecordSecurityEvent(null, "auth.password_reset_requested", false, request.Email); return Ok(generic); }
        var raw = await users.GeneratePasswordResetTokenAsync(user);
        var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(raw));
        var url = QueryHelpers.AddQueryString(configuration["Client:BaseUrl"]?.TrimEnd('/') + "/reset-password", new Dictionary<string, string?> { ["email"] = user.Email, ["token"] = token });
        try { await email.SendAsync(user.Email!, "Reset your Raju Tent House password", $"<p>A password reset was requested for your account.</p><p><a href=\"{HtmlEncoder.Default.Encode(url)}\">Reset password</a></p>", ct); }
        catch (Exception ex) { logger.LogError(ex, "Password reset email failed"); }
        await RecordSecurityEvent(user.Id, "auth.password_reset_requested", true, user.Email);
        return Ok(generic);
    }

    [AllowAnonymous, EnableRateLimiting("auth"), HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null || !user.EmailConfirmed) return BadRequest(new { message = "The reset link is invalid or expired." });
        string raw;
        try { raw = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token)); }
        catch { return BadRequest(new { message = "The reset link is invalid or expired." }); }
        var result = await users.ResetPasswordAsync(user, raw, request.NewPassword);
        if (!result.Succeeded) { await RecordSecurityEvent(user.Id, "auth.password_reset_failed", false, user.Email); return BadRequest(new { message = "Password could not be reset. The link may be expired or already used.", errors = result.Errors.Select(x => x.Description) }); }
        await users.UpdateSecurityStampAsync(user);
        await RevokeAllSessions(user.Id, "auth.password_reset_revoked_sessions", ct);
        await RecordSecurityEvent(user.Id, "auth.password_reset_succeeded", true, user.Email);
        return Ok(new { message = "Password reset successfully. All sessions were revoked; sign in again." });
    }

    [Authorize, HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) { await RecordSecurityEvent(user.Id, "auth.password_change_failed", false, user.Email); return BadRequest(new { message = "Password could not be changed.", errors = result.Errors.Select(x => x.Description) }); }
        await users.UpdateSecurityStampAsync(user);
        await RevokeAllSessions(user.Id, "auth.password_changed_revoked_sessions", ct);
        ClearRefreshCookie();
        await RecordSecurityEvent(user.Id, "auth.password_changed", true, user.Email);
        return Ok(new { message = "Password changed. Sign in again on this device and any other devices." });
    }

    [Authorize, HttpGet("login-history")]
    public async Task<IActionResult> LoginHistory([FromQuery] int take = 30, CancellationToken ct = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        take = Math.Clamp(take, 1, 100);
        var events = await db.SecurityEvents.AsNoTracking()
            .Where(x => x.UserId == userId && (x.EventType.StartsWith("auth.login") || x.EventType.StartsWith("auth.account_locked") || x.EventType.StartsWith("auth.two_factor")))
            .OrderByDescending(x => x.CreatedAtUtc).Take(take)
            .Select(x => new { x.EventType, x.Succeeded, x.IpAddress, x.UserAgent, x.CreatedAtUtc, x.Details }).ToListAsync(ct);
        return Ok(events);
    }

    [Authorize, HttpGet("sessions")]
    public async Task<IActionResult> Sessions(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var sessions = await db.RefreshSessions.AsNoTracking().Where(x => x.UserId == userId && x.RevokedAtUtc == null && x.ExpiresAtUtc > DateTime.UtcNow)
            .OrderByDescending(x => x.CreatedAtUtc).Select(x => new { x.Id, x.DeviceName, x.IpAddress, x.UserAgent, x.CreatedAtUtc, x.ExpiresAtUtc }).ToListAsync(ct);
        return Ok(sessions);
    }

    [Authorize, HttpDelete("sessions/{id:guid}")]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var session = await db.RefreshSessions.SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (session is null) return NotFound();
        session.RevokedAtUtc = DateTime.UtcNow; await db.SaveChangesAsync(ct);
        await RecordSecurityEvent(userId, "auth.session_revoked", true, id.ToString());
        return NoContent();
    }

    [Authorize(Roles = "Admin,Owner"), HttpPost("2fa/setup")]
    public async Task<IActionResult> SetupTwoFactor()
    {
        var user = await users.GetUserAsync(User); if (user is null) return Unauthorized();
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key)) { var reset = await users.ResetAuthenticatorKeyAsync(user); if (!reset.Succeeded) return BadRequest(); key = await users.GetAuthenticatorKeyAsync(user); }
        var issuer = Uri.EscapeDataString("Raju Tent House"); var account = Uri.EscapeDataString(user.Email ?? user.UserName ?? user.Id);
        return Ok(new { sharedKey = FormatKey(key!), authenticatorUri = $"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6" });
    }

    [Authorize(Roles = "Admin,Owner"), HttpPost("2fa/enable")]
    public async Task<IActionResult> EnableTwoFactor(VerifyAuthenticatorRequest request)
    {
        var user = await users.GetUserAsync(User); if (user is null) return Unauthorized();
        var code = request.Code.Replace(" ", "").Replace("-", "");
        var valid = await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, code);
        if (!valid) { await RecordSecurityEvent(user.Id, "auth.2fa_enable_failed", false, user.Email); return BadRequest(new { message = "Authenticator code is invalid." }); }
        var result = await users.SetTwoFactorEnabledAsync(user, true);
        if (!result.Succeeded) return BadRequest(new { errors = result.Errors.Select(e => e.Description) });
        var recoveryCodes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await RecordSecurityEvent(user.Id, "auth.2fa_enabled", true, user.Email);
        return Ok(new { message = "Two-factor authentication enabled. Store these recovery codes securely; they are shown only once.", recoveryCodes });
    }

    [Authorize, RequirePermission("Users.View"), HttpGet("staff")]
    public async Task<IActionResult> GetStaff()
    {
        var staff = await users.Users.Where(x => x.Email != null).OrderBy(x => x.FullName).ToListAsync();
        var result = new List<object>();
        foreach (var user in staff) { var userRoles = await users.GetRolesAsync(user); if (userRoles.Any(r => r != "Customer")) result.Add(new { user.Id, user.FullName, user.Email, user.PhoneNumber, user.IsActive, Roles = userRoles }); }
        return Ok(result);
    }

    [Authorize, RequirePermission("Users.Deactivate"), HttpPatch("staff/{id}")]
    public async Task<IActionResult> SetStaffStatus(string id, [FromBody] StaffStatusRequest request)
    {
        if (id == User.FindFirstValue(ClaimTypes.NameIdentifier)) return BadRequest(new { message = "You cannot deactivate your own account." });
        var user = await users.FindByIdAsync(id); if (user is null) return NotFound();
        user.IsActive = request.IsActive; var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return BadRequest(new { errors = result.Errors.Select(e => e.Description) });
        await users.UpdateSecurityStampAsync(user); await RevokeAllSessions(user.Id, "auth.account_status_changed", CancellationToken.None);
        await RecordSecurityEvent(user.Id, request.IsActive ? "auth.account_activated" : "auth.account_deactivated", true, user.Email);
        return Ok(new { user.Id, user.FullName, user.Email, user.IsActive });
    }

    [Authorize, RequirePermission("Users.Create"), HttpPost("staff")]
    public async Task<IActionResult> CreateStaff(CreateStaffRequest request)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Manager", "BookingStaff", "Accountant", "InventoryManager", "EventCoordinator", "Staff", "Auditor" };
        if (!allowed.Contains(request.Role)) return BadRequest(new { message = "This role cannot be assigned through staff creation. Owner/Admin access must be provisioned separately by a trusted owner." });
        var emailAddress = request.Email.Trim().ToLowerInvariant();
        var username = string.IsNullOrWhiteSpace(request.Username) ? emailAddress : request.Username.Trim();
        if (username.Length < 3 || username.Length > 50 || username.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '_' or '-')))
            return BadRequest(new { message = "Username must be 3–50 characters and may contain letters, numbers, dots, underscores or hyphens." });
        var user = new AppUser { UserName = username, Email = emailAddress, FullName = request.FullName.Trim(), PhoneNumber = request.Phone?.Trim(), EmailConfirmed = true, IsActive = true };
        var result = await users.CreateAsync(user, request.Password);
        if (!result.Succeeded) return BadRequest(new { message = "Staff account could not be created.", errors = result.Errors.Select(e => e.Description) });
        var roleResult = await users.AddToRoleAsync(user, request.Role);
        if (!roleResult.Succeeded) { await users.DeleteAsync(user); return BadRequest(new { errors = roleResult.Errors.Select(e => e.Description) }); }
        await RecordSecurityEvent(user.Id, "auth.staff_created", true, $"{emailAddress}; role={request.Role}");
        return Created($"api/auth/staff/{user.Id}", new { user.Id, user.FullName, user.UserName, user.Email, role = request.Role });
    }

    private async Task<LoginResponse> IssueSession(AppUser user, string? deviceName, CancellationToken ct)
    {
        var secret = TokenService.CreateRefreshSecret();
        var absoluteExpiry = tokens.AbsoluteExpiryUtc;
        var refreshExpiry = MinDate(tokens.RefreshExpiryUtc, absoluteExpiry);
        var session = NewSession(user.Id, secret, deviceName, Guid.NewGuid(), absoluteExpiry, refreshExpiry);
        db.RefreshSessions.Add(session);
        await db.SaveChangesAsync(ct);
        SetRefreshCookie(secret, refreshExpiry);
        var (access, expires) = await tokens.CreateAsync(user, session.Id);
        var userRoles = await users.GetRolesAsync(user);
        return new LoginResponse(access, expires, user.FullName, user.Email ?? string.Empty, userRoles, await tokens.GetPermissionsAsync(userRoles));
    }

    private RefreshSession NewSession(string userId, string secret, string? deviceName, Guid? familyId = null, DateTime? absoluteExpiry = null, DateTime? refreshExpiry = null) => new()
    {
        UserId = userId, FamilyId = familyId ?? Guid.NewGuid(), TokenHash = TokenService.HashRefreshSecret(secret), DeviceName = string.IsNullOrWhiteSpace(deviceName) ? GetDeviceName() : deviceName.Trim()[..Math.Min(deviceName.Trim().Length, 200)],
        IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers["User-Agent"].ToString()[..Math.Min(Request.Headers["User-Agent"].ToString().Length, 512)],
        CreatedAtUtc = DateTime.UtcNow, LastUsedAtUtc = DateTime.UtcNow, AbsoluteExpiresAtUtc = absoluteExpiry ?? tokens.AbsoluteExpiryUtc,
        ExpiresAtUtc = refreshExpiry ?? MinDate(tokens.RefreshExpiryUtc, absoluteExpiry ?? tokens.AbsoluteExpiryUtc)
    };

    private static DateTime MinDate(DateTime first, DateTime second) => first <= second ? first : second;

    private void SetRefreshCookie(string secret, DateTime expires)
    {
        Response.Cookies.Append(RefreshCookie, secret, new CookieOptions
        { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/api/auth", Expires = new DateTimeOffset(expires), IsEssential = true });
        // Double-submit CSRF token: readable by this origin's React app, never contains the refresh secret.
        Response.Cookies.Append(CsrfCookie, WebEncoders.Base64UrlEncode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), new CookieOptions
        { HttpOnly = false, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", Expires = new DateTimeOffset(expires), IsEssential = true });
    }
    private void ClearRefreshCookie()
    {
        Response.Cookies.Delete(RefreshCookie, new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/api/auth", IsEssential = true });
        Response.Cookies.Delete(CsrfCookie, new CookieOptions { HttpOnly = false, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", IsEssential = true });
    }
    private string GetDeviceName() => Request.Headers["User-Agent"].ToString() is { Length: > 0 } ua ? ua[..Math.Min(ua.Length, 200)] : "Unknown device";

    private async Task RevokeAllSessions(string userId, string reason, CancellationToken ct)
    {
        var active = await db.RefreshSessions.Where(x => x.UserId == userId && x.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var session in active) session.RevokedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await RecordSecurityEvent(userId, reason, true, $"revoked={active.Count}");
    }

    private async Task RecordSecurityEvent(string? userId, string eventType, bool succeeded, string? identifier)
    {
        db.SecurityEvents.Add(new SecurityEvent { UserId = userId, EventType = eventType, Succeeded = succeeded, Identifier = identifier is null ? null : identifier[..Math.Min(identifier.Length, 254)], IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers["User-Agent"].ToString()[..Math.Min(Request.Headers["User-Agent"].ToString().Length, 512)], CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private static string FormatKey(string key) => string.Join(" ", Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4))));
    public sealed record VerifyEmailRequest([Required, EmailAddress] string Email, [Required] string Token);
    public sealed record StaffStatusRequest(bool IsActive);
}
