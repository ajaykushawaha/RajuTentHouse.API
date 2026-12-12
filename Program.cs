using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Services;
using RajuTentHouse.API.Security;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"), sql => sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null)));
builder.Services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(1));
builder.Services.AddIdentityCore<AppUser>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 10;
    options.Password.RequireDigit = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Lockout.AllowedForNewUsers = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
})
.AddRoles<IdentityRole>()
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders()
.AddSignInManager<SignInManager<AppUser>>();

var jwtKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Configure Jwt:Key using user-secrets or an environment variable.");
if (Encoding.UTF8.GetByteCount(jwtKey) < 32) throw new InvalidOperationException("Jwt:Key must be at least 32 bytes.");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidateAudience = true, ValidAudience = builder.Configuration["Jwt:Audience"],
        ValidateLifetime = true, ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ClockSkew = TimeSpan.FromSeconds(30)
    };
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<AppUser>>();
            var userId = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var tokenStamp = context.Principal?.FindFirst("security_stamp")?.Value;
            var sessionValue = context.Principal?.FindFirst("sid")?.Value;
            var user = userId is null ? null : await userManager.FindByIdAsync(userId);
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var sessionValid = Guid.TryParse(sessionValue, out var sessionId) && await db.RefreshSessions.AnyAsync(x =>
                x.Id == sessionId && x.UserId == userId && x.RevokedAtUtc == null &&
                x.ExpiresAtUtc > now && x.AbsoluteExpiresAtUtc > now);
            if (user is null || !user.IsActive || tokenStamp is null || tokenStamp != await userManager.GetSecurityStampAsync(user) || !sessionValid)
                context.Fail("The access token or its session is no longer valid.");
        }
    };
});
builder.Services.AddAuthorization();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddTransient<IEmailSender, SmtpEmailSender>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
});
builder.Services.AddCors(options => options.AddPolicy("ReactClient", policy => policy
    .WithOrigins(builder.Configuration.GetSection("AllowedOrigins").Get<string[]>() ?? ["http://localhost:5173"])
    .WithHeaders("Authorization", "Content-Type", "X-CSRF-TOKEN")
    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
    .AllowCredentials()));
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Raju Tent House API", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme { Name = "Authorization", Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", In = ParameterLocation.Header, Description = "Paste your JWT token." });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement { { new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }, Array.Empty<string>() } });
});

var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    context.Response.Headers["Cache-Control"] = context.Request.Path.StartsWithSegments("/api/auth") ? "no-store" : "private, no-cache";
    await next();
});
app.UseSwagger();
app.UseSwaggerUI();
app.UseHttpsRedirection();
app.UseCors("ReactClient");
// Cookie-authenticated refresh/logout requests require a double-submit CSRF token.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var isCookieMutation = HttpMethods.IsPost(context.Request.Method) &&
        (path.Equals("/api/auth/refresh", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase));
    if (isCookieMutation)
    {
        var cookie = context.Request.Cookies["rth_csrf"];
        var header = context.Request.Headers["X-CSRF-TOKEN"].ToString();
        var origin = context.Request.Headers.Origin.ToString();
        var allowedOrigins = app.Configuration.GetSection("AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
        var originAllowed = !string.IsNullOrWhiteSpace(origin) && allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase);
        var csrfValid = !string.IsNullOrWhiteSpace(cookie) && !string.IsNullOrWhiteSpace(header) &&
            System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(cookie), System.Text.Encoding.UTF8.GetBytes(header));
        if (!originAllowed || !csrfValid) { context.Response.StatusCode = StatusCodes.Status403Forbidden; await context.Response.WriteAsJsonAsync(new { message = "CSRF validation failed. Refresh the page and try again." }); return; }
    }
    await next();
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseStaticFiles();
app.MapControllers();

// Create roles and optionally a first administrator from environment variables.
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
    var userManager = services.GetRequiredService<UserManager<AppUser>>();
    foreach (var roleName in new[] { "Admin", "Owner", "Manager", "BookingStaff", "Accountant", "InventoryManager", "EventCoordinator", "Staff", "Auditor", "Customer" })
    {
        if (!await roleManager.RoleExistsAsync(roleName)) await roleManager.CreateAsync(new IdentityRole(roleName));
        var role = await roleManager.FindByNameAsync(roleName);
        if (role is not null)
        {
            var claims = await roleManager.GetClaimsAsync(role);
            var defaultPermissions = PermissionCatalog.RolePermissions.TryGetValue(roleName, out var permissions) ? permissions : Array.Empty<string>();
            foreach (var permission in defaultPermissions)
            {
                if (!claims.Any(c => c.Type == PermissionCatalog.ClaimType && string.Equals(c.Value, permission, StringComparison.OrdinalIgnoreCase)))
                    await roleManager.AddClaimAsync(role, new System.Security.Claims.Claim(PermissionCatalog.ClaimType, permission));
            }
        }
    }

    var legacyUsersWithoutLockout = await userManager.Users.Where(x => !x.LockoutEnabled).ToListAsync();
    foreach (var existingUser in legacyUsersWithoutLockout) { existingUser.LockoutEnabled = true; await userManager.UpdateAsync(existingUser); }

    var adminEmail = builder.Configuration["SeedAdmin:Email"];
    var adminPassword = builder.Configuration["SeedAdmin:Password"];
    if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
    {
        var admin = await userManager.FindByEmailAsync(adminEmail);
        if (admin is null)
        {
            admin = new AppUser { UserName = adminEmail, Email = adminEmail, FullName = builder.Configuration["SeedAdmin:FullName"] ?? "Raju Tent House Admin", EmailConfirmed = true, IsActive = true, LockoutEnabled = true };
            var created = await userManager.CreateAsync(admin, adminPassword);
            if (!created.Succeeded) throw new InvalidOperationException("Could not create seed administrator: " + string.Join("; ", created.Errors.Select(e => e.Description)));
        }
        var trustedRole = builder.Configuration["SeedAdmin:Role"] ?? "Owner";
        if (trustedRole is not ("Owner" or "Admin"))
            throw new InvalidOperationException("SeedAdmin:Role must be either Owner or Admin. Elevated access cannot be seeded as an arbitrary role.");
        var roleResult = await userManager.AddToRoleAsync(admin, trustedRole);
        if (!roleResult.Succeeded && !await userManager.IsInRoleAsync(admin, trustedRole))
            throw new InvalidOperationException("Could not assign the trusted administrator role: " + string.Join("; ", roleResult.Errors.Select(e => e.Description)));
    }
}

// Seed starter service catalog only when the table is empty.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (!await db.ServiceOfferings.AnyAsync())
    {
        db.ServiceOfferings.AddRange(
            new ServiceOffering { Name = "Tent & Canopy Setup", Category = "Tent & Canopy", Description = "Weather-aware tent, canopy and covered seating arrangements.", StartingPrice = 15000, PriceUnit = "per event", SortOrder = 1 },
            new ServiceOffering { Name = "Wedding & Reception Decoration", Category = "Decoration", Description = "Stage styling, floral themes, entrance décor and mandap arrangements.", StartingPrice = 25000, PriceUnit = "per event", SortOrder = 2 },
            new ServiceOffering { Name = "Chairs, Tables & Furniture", Category = "Furniture", Description = "Guest seating, dining tables and furniture rental.", StartingPrice = 20, PriceUnit = "per item", SortOrder = 3 },
            new ServiceOffering { Name = "Lighting & Sound", Category = "Lighting & Sound", Description = "Event lighting, sound systems and stage illumination.", StartingPrice = 8000, PriceUnit = "per event", SortOrder = 4 },
            new ServiceOffering { Name = "Stage & Mandap Setup", Category = "Stage", Description = "Custom stage, mandap and ceremonial setup.", StartingPrice = 12000, PriceUnit = "per event", SortOrder = 5 },
            new ServiceOffering { Name = "Catering Area Setup", Category = "Event Setup", Description = "Dining layout, buffet tables and guest flow arrangement.", StartingPrice = 7000, PriceUnit = "per event", SortOrder = 6 });
        await db.SaveChangesAsync();
    }
}

app.Run();
