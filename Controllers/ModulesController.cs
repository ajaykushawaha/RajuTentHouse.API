using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;

namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/modules")]
public sealed class ModulesController(AppDbContext db) : ControllerBase
{
    private static readonly HashSet<string> Modules = new(StringComparer.OrdinalIgnoreCase)
    {
        "users-roles", "events", "payments", "income-expenses", "staff-labour", "vehicles-logistics",
        "suppliers-purchases", "damage-maintenance", "gallery-website", "notifications", "reports-analytics",
        "audit-register", "system-settings", "contracts", "deliveries-returns", "supplier-contacts"
    };

    private static readonly HashSet<string> AdminOnly = new(StringComparer.OrdinalIgnoreCase)
    { "users-roles", "system-settings" };

    private static readonly HashSet<string> ReadOnly = new(StringComparer.OrdinalIgnoreCase)
    { "reports-analytics", "audit-register" };

    private static readonly Dictionary<string, string[]> ReadRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["users-roles"] = ["Admin"],
        ["events"] = ["Admin", "Manager", "EventCoordinator", "Staff", "BookingStaff"],
        ["payments"] = ["Admin", "Accountant"],
        ["income-expenses"] = ["Admin", "Accountant"],
        ["staff-labour"] = ["Admin", "Manager", "EventCoordinator"],
        ["vehicles-logistics"] = ["Admin", "Manager", "InventoryManager", "EventCoordinator", "Staff"],
        ["suppliers-purchases"] = ["Admin", "Manager", "InventoryManager", "Accountant"],
        ["damage-maintenance"] = ["Admin", "Manager", "InventoryManager", "Staff"],
        ["gallery-website"] = ["Admin", "Manager", "BookingStaff"],
        ["notifications"] = ["Admin", "Manager", "BookingStaff", "EventCoordinator"],
        ["reports-analytics"] = ["Admin", "Manager", "Accountant", "Auditor"],
        ["audit-register"] = ["Admin", "Auditor"],
        ["system-settings"] = ["Admin"],
        ["contracts"] = ["Admin", "Manager", "BookingStaff", "Accountant"],
        ["deliveries-returns"] = ["Admin", "Manager", "InventoryManager", "EventCoordinator", "Staff"],
        ["supplier-contacts"] = ["Admin", "Manager", "InventoryManager"]
    };

    [HttpGet("{moduleKey}")]
    public async Task<IActionResult> List(string moduleKey, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
    {
        if (!ValidateModule(moduleKey, out var key)) return NotFound();
        if (!CanRead(key) || !HasPermission(ReadPermission(key))) return Forbid();
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.ModuleRecords.AsNoTracking().Where(x => x.ModuleKey == key);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Name.Contains(term) || (x.Reference != null && x.Reference.Contains(term)) || (x.Status != null && x.Status.Contains(term)));
        }
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(x => x.UpdatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return Ok(new { items, total, page, pageSize });
    }

    [HttpPost("{moduleKey}")]
    public async Task<IActionResult> Create(string moduleKey, [FromBody] ModuleRecord input)
    {
        if (!ValidateModule(moduleKey, out var key)) return NotFound();
        if (!CanWrite(key) || !HasPermission(WritePermission(key))) return Forbid();
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 160) return BadRequest(new { message = "Name is required and must be 160 characters or fewer." });
        if (input.Amount is < 0) return BadRequest(new { message = "Amount cannot be negative." });
        if (input.Reference?.Length > 120 || input.Notes?.Length > 2000 || input.Status?.Length > 40) return BadRequest(new { message = "Reference, notes, or status exceeds the allowed length." });
        input.Id = Guid.NewGuid(); input.ModuleKey = key; input.Name = input.Name.Trim();
        input.CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        input.CreatedAtUtc = input.UpdatedAtUtc = DateTime.UtcNow;
        db.ModuleRecords.Add(input); await db.SaveChangesAsync();
        return Created($"/api/modules/{key}/{input.Id}", input);
    }

    [HttpPut("{moduleKey}/{id:guid}")]
    public async Task<IActionResult> Update(string moduleKey, Guid id, [FromBody] ModuleRecord input)
    {
        if (!ValidateModule(moduleKey, out var key)) return NotFound();
        if (!CanWrite(key) || !HasPermission(UpdatePermission(key))) return Forbid();
        var item = await db.ModuleRecords.FirstOrDefaultAsync(x => x.Id == id && x.ModuleKey == key);
        if (item is null) return NotFound();
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 160) return BadRequest(new { message = "Name is required and must be 160 characters or fewer." });
        if (input.Amount is < 0) return BadRequest(new { message = "Amount cannot be negative." });
        if (input.Reference?.Length > 120 || input.Notes?.Length > 2000 || input.Status?.Length > 40) return BadRequest(new { message = "Reference, notes, or status exceeds the allowed length." });
        item.Name = input.Name.Trim(); item.Status = string.IsNullOrWhiteSpace(input.Status) ? "Open" : input.Status.Trim();
        item.Amount = input.Amount; item.EventDate = input.EventDate; item.Reference = input.Reference?.Trim(); item.Notes = input.Notes?.Trim(); item.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(); return Ok(item);
    }

    [HttpDelete("{moduleKey}/{id:guid}")]
    public async Task<IActionResult> Delete(string moduleKey, Guid id)
    {
        if (!ValidateModule(moduleKey, out var key)) return NotFound();
        // Payments must be refunded through the payment-specific refund ledger; deleting a generic register row is not a refund.
        if (key.Equals("payments", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Payment records cannot be deleted. Use POST /api/payments/{paymentId}/refunds with Payments.Refund permission." });
        if (!CanWrite(key) || ReadOnly.Contains(key) || !HasPermission(DeletePermission(key))) return Forbid();
        var item = await db.ModuleRecords.FirstOrDefaultAsync(x => x.Id == id && x.ModuleKey == key);
        if (item is null) return NotFound();
        db.ModuleRecords.Remove(item); await db.SaveChangesAsync(); return NoContent();
    }


    private bool HasPermission(string permission) => User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, permission);
    private static string ReadPermission(string key) => key switch
    {
        "users-roles" => "Users.View", "events" => "Events.View", "payments" => "Payments.View", "income-expenses" => "Income.View", "staff-labour" => "Staff.View", "vehicles-logistics" => "Logistics.Manage", "suppliers-purchases" => "Suppliers.Manage", "damage-maintenance" => "Maintenance.Manage", "gallery-website" => "Gallery.Manage", "notifications" => "Notifications.Manage", "reports-analytics" => "Reports.Operational", "audit-register" => "Audit.View", "system-settings" => "Settings.Manage", "contracts" => "Quotations.View", "deliveries-returns" => "Logistics.Manage", "supplier-contacts" => "Suppliers.Manage", _ => "Dashboard.View"
    };
    private static string WritePermission(string key) => key switch
    {
        "payments" => "Payments.Create", "income-expenses" => "Expenses.Create", "users-roles" => "Users.AssignRoles", "events" => "Events.Manage", "staff-labour" => "Staff.Manage", "contracts" => "Quotations.Create", "damage-maintenance" => "Maintenance.Manage", "gallery-website" => "Gallery.Manage", "notifications" => "Notifications.Manage", "suppliers-purchases" => "Suppliers.Manage", "vehicles-logistics" or "deliveries-returns" => "Logistics.Manage", "system-settings" => "Settings.Manage", _ => ReadPermission(key)
    };
    private static string UpdatePermission(string key) => key switch
    {
        "payments" => "Payments.Create", "income-expenses" => "Expenses.Create", "events" => "Events.Manage", "contracts" => "Quotations.Update", "system-settings" => "Settings.Manage", _ => WritePermission(key)
    };
    private static string DeletePermission(string key) => key switch
    {
        "payments" => "Payments.Refund", "income-expenses" => "Expenses.Approve", "users-roles" => "Users.AssignRoles", "system-settings" => "Settings.Manage", _ => WritePermission(key)
    };

    private bool ValidateModule(string value, out string key)
    {
        key = Modules.FirstOrDefault(x => x.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        return key.Length > 0;
    }
    private bool HasAnyRole(IEnumerable<string> roles) => roles.Any(role => User.IsInRole(role));
    private bool CanRead(string key) => AdminOnly.Contains(key) ? User.IsInRole("Admin") || User.IsInRole("Owner") : HasPermission(ReadPermission(key));
    private bool CanWrite(string key)
    {
        if (!CanRead(key) || ReadOnly.Contains(key)) return false;
        if (AdminOnly.Contains(key)) return User.IsInRole("Admin") || User.IsInRole("Owner");
        if (User.IsInRole("Auditor")) return false;
        return HasPermission(WritePermission(key));
    }
}
