using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/inventory-workflows")]
public sealed class InventoryAdminWorkflowsController(AppDbContext db) : ControllerBase
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? "unknown";

    public sealed record CategoryInput(string Name, string? Description, string? ParentCategory, bool IsActive = true);
    [HttpGet("categories"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Categories([FromQuery] bool includeInactive = false, [FromQuery] string? search = null)
    {
        var q = db.InventoryCategories.AsNoTracking().AsQueryable();
        if (!includeInactive) q = q.Where(x => x.IsActive);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => x.Name.Contains(search));
        return Ok(await q.OrderBy(x => x.Name).ToListAsync());
    }
    [HttpPost("categories"), RequirePermission("Inventory.Categories.Manage")]
    public async Task<IActionResult> CreateCategory(CategoryInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 80) return BadRequest(new { message = "Category name is required and must be at most 80 characters." });
        var name = input.Name.Trim();
        if (await db.InventoryCategories.AnyAsync(x => x.Name.ToLower() == name.ToLower())) return Conflict(new { message = "A category with this name already exists." });
        var category = new InventoryCategory { Name = name, Description = input.Description?.Trim(), ParentCategory = input.ParentCategory?.Trim(), IsActive = input.IsActive };
        db.InventoryCategories.Add(category); await db.SaveChangesAsync(); return Created($"/api/inventory-workflows/categories/{category.Id}", category);
    }
    [HttpPut("categories/{id:guid}"), RequirePermission("Inventory.Categories.Manage")]
    public async Task<IActionResult> UpdateCategory(Guid id, CategoryInput input)
    {
        var category = await db.InventoryCategories.FindAsync(id); if (category is null) return NotFound();
        if (category.IsSystem) return Conflict(new { message = "System categories cannot be renamed or removed; you can deactivate them." });
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 80) return BadRequest(new { message = "Category name is required and must be at most 80 characters." });
        var name = input.Name.Trim();
        if (await db.InventoryCategories.AnyAsync(x => x.Id != id && x.Name.ToLower() == name.ToLower())) return Conflict(new { message = "A category with this name already exists." });
        category.Name = name; category.Description = input.Description?.Trim(); category.ParentCategory = input.ParentCategory?.Trim(); category.IsActive = input.IsActive; category.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(); return Ok(category);
    }
    [HttpDelete("categories/{id:guid}"), RequirePermission("Inventory.Categories.Manage")]
    public async Task<IActionResult> DeactivateCategory(Guid id)
    {
        var category = await db.InventoryCategories.FindAsync(id); if (category is null) return NotFound();
        if (await db.InventoryItems.AnyAsync(x => x.Category == category.Name && x.ArchivedAtUtc == null)) return Conflict(new { message = "This category is in use by inventory items. Reassign those items before deactivating it." });
        category.IsActive = false; category.UpdatedAtUtc = DateTime.UtcNow; await db.SaveChangesAsync(); return NoContent();
    }

    public sealed record AdjustmentInput(Guid InventoryItemId, string AdjustmentType, int Quantity, string Reason);
    [HttpGet("adjustments"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Adjustments([FromQuery] string? status = null)
    {
        var q = db.StockAdjustmentRequests.AsNoTracking().Include(x => x.InventoryItem).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        return Ok(await q.OrderByDescending(x => x.RequestedAtUtc).Take(500).ToListAsync());
    }
    [HttpPost("adjustments"), RequirePermission("Inventory.AdjustStock")]
    public async Task<IActionResult> RequestAdjustment(AdjustmentInput input)
    {
        var validTypes = new[] { "AdjustmentIn", "AdjustmentOut", "Damage", "Lost", "Repair" };
        if (!validTypes.Contains(input.AdjustmentType) || input.Quantity < 1 || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500)
            return BadRequest(new { message = "Select a supported adjustment type, quantity above zero, and a reason (max 500 characters)." });
        if (!await db.InventoryItems.AnyAsync(x => x.Id == input.InventoryItemId && x.ArchivedAtUtc == null)) return NotFound(new { message = "Inventory item not found." });
        var row = new StockAdjustmentRequest { InventoryItemId = input.InventoryItemId, AdjustmentType = input.AdjustmentType, Quantity = input.Quantity, Reason = input.Reason.Trim(), RequestedByUserId = UserId };
        db.StockAdjustmentRequests.Add(row); await db.SaveChangesAsync(); return Created($"/api/inventory-workflows/adjustments/{row.Id}", row);
    }
    [HttpPost("adjustments/{id:guid}/review"), RequirePermission("Inventory.Adjustments.Approve")]
    public async Task<IActionResult> ReviewAdjustment(Guid id, [FromBody] AdjustmentReviewInput input)
    {
        var row = await db.StockAdjustmentRequests.Include(x => x.InventoryItem).FirstOrDefaultAsync(x => x.Id == id);
        if (row is null) return NotFound(); if (row.Status != "Pending") return Conflict(new { message = "Only pending adjustments can be reviewed." });
        if (row.RequestedByUserId == UserId) return Conflict(new { message = "The requester cannot approve their own stock adjustment." });
        if (!input.Approve)
        {
            row.Status = "Rejected"; row.ReviewNote = input.Note?.Trim(); row.ReviewedByUserId = UserId; row.ReviewedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(); return Ok(row);
        }
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var item = await db.InventoryItems.FirstOrDefaultAsync(x => x.Id == row.InventoryItemId && x.ArchivedAtUtc == null);
        if (item is null) return Conflict(new { message = "The inventory item is no longer active." });
        switch (row.AdjustmentType)
        {
            case "AdjustmentIn": item.QuantityTotal = checked(item.QuantityTotal + row.Quantity); break;
            case "AdjustmentOut": case "Lost":
                if (row.Quantity > item.QuantityTotal - item.QuantityDamaged) return Conflict(new { message = "Adjustment exceeds usable owned stock." });
                item.QuantityTotal -= row.Quantity; break;
            case "Damage":
                if (row.Quantity > item.QuantityTotal - item.QuantityDamaged) return Conflict(new { message = "Damage quantity exceeds usable stock." });
                item.QuantityDamaged += row.Quantity; item.Condition = "Needs Repair"; break;
            case "Repair":
                if (row.Quantity > item.QuantityDamaged) return Conflict(new { message = "Repair quantity exceeds damaged stock." });
                item.QuantityDamaged -= row.Quantity; item.Condition = item.QuantityDamaged == 0 ? "Good" : "Needs Repair"; break;
        }
        item.UpdatedAtUtc = DateTime.UtcNow; row.Status = "Approved"; row.ReviewNote = input.Note?.Trim(); row.ReviewedByUserId = UserId; row.ReviewedAtUtc = DateTime.UtcNow;
        db.StockTransactions.Add(new StockTransaction { InventoryItemId = item.Id, Type = row.AdjustmentType, Quantity = row.Quantity, Reference = $"ADJ-{row.Id.ToString("N")[..8].ToUpperInvariant()}", Notes = row.Reason + (string.IsNullOrWhiteSpace(input.Note) ? "" : $" | Review: {input.Note.Trim()}"), CreatedByUserId = UserId });
        await db.SaveChangesAsync(); await tx.CommitAsync(); return Ok(row);
    }
    public sealed record AdjustmentReviewInput(bool Approve, string? Note);

    public sealed record DeliveryItemInput(Guid InventoryItemId, int Quantity);
    public sealed record DeliveryInput(Guid BookingId, string ScheduleType, DateTime ScheduledAtUtc, string? AssignedWorker, string? Vehicle, string? Venue, string? Notes, List<DeliveryItemInput> Items);
    [HttpGet("delivery-schedules"), RequirePermission("Logistics.View")]
    public async Task<IActionResult> DeliverySchedules([FromQuery] string? status = null)
    {
        var q = db.DeliverySchedules.AsNoTracking().Include(x => x.Booking).Include(x => x.Items).ThenInclude(x => x.InventoryItem).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        var rows = await q.OrderBy(x => x.ScheduledAtUtc).Take(500).ToListAsync();
        return Ok(rows.Select(DeliveryView));
    }
    private static object DeliveryView(DeliverySchedule x) => new { x.Id, x.BookingId, booking = x.Booking is null ? null : new { x.Booking.Id, x.Booking.CustomerName, x.Booking.EventType, x.Booking.EventDate, x.Booking.Venue, x.Booking.Status }, x.ScheduleType, x.ScheduledAtUtc, x.CompletedAtUtc, x.AssignedWorker, x.Vehicle, x.Venue, x.Notes, x.Status, x.CreatedAtUtc, items = x.Items.Select(i => new { i.Id, i.InventoryItemId, inventoryItem = i.InventoryItem is null ? null : new { i.InventoryItem.Id, i.InventoryItem.Name, i.InventoryItem.Category, i.InventoryItem.Unit }, i.Quantity, i.Status }) };
    [HttpPost("delivery-schedules"), RequirePermission("Logistics.Manage")]
    public async Task<IActionResult> CreateDeliverySchedule(DeliveryInput input)
    {
        if (input.ScheduledAtUtc == default || input.Items is null || input.Items.Any(x => x.Quantity < 1) || input.Items.Select(x => x.InventoryItemId).Distinct().Count() != input.Items.Count)
            return BadRequest(new { message = "Choose a schedule date and valid, non-duplicate item quantities." });
        var booking = await db.Bookings.FirstOrDefaultAsync(x => x.Id == input.BookingId);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (!string.Equals(booking.Status, "Confirmed", StringComparison.OrdinalIgnoreCase)) return Conflict(new { message = "Delivery/setup schedules can only be created for confirmed bookings." });
        var itemIds = input.Items.Select(x => x.InventoryItemId).ToArray();
        if (await db.InventoryItems.CountAsync(x => itemIds.Contains(x.Id) && x.IsActive && x.ArchivedAtUtc == null) != itemIds.Length) return BadRequest(new { message = "One or more items are inactive or missing." });
        foreach (var line in input.Items)
        {
            var reservation = await db.BookingInventoryReservations.FirstOrDefaultAsync(x => x.BookingId == input.BookingId && x.InventoryItemId == line.InventoryItemId && x.ReleasedAtUtc == null);
            if (reservation is null || line.Quantity > reservation.Quantity) return Conflict(new { message = "Every scheduled inventory item must have an active booking allocation for at least the scheduled quantity." });
        }
        var schedule = new DeliverySchedule { BookingId = booking.Id, ScheduleType = string.IsNullOrWhiteSpace(input.ScheduleType) ? "Delivery" : input.ScheduleType.Trim(), ScheduledAtUtc = input.ScheduledAtUtc, AssignedWorker = input.AssignedWorker?.Trim(), Vehicle = input.Vehicle?.Trim(), Venue = input.Venue?.Trim() ?? booking.Venue, Notes = input.Notes?.Trim(), CreatedByUserId = UserId, Items = input.Items.Select(x => new DeliveryScheduleItem { InventoryItemId = x.InventoryItemId, Quantity = x.Quantity }).ToList() };
        db.DeliverySchedules.Add(schedule); await db.SaveChangesAsync();
        await db.Entry(schedule).Reference(x => x.Booking).LoadAsync();
        await db.Entry(schedule).Collection(x => x.Items).Query().Include(x => x.InventoryItem).LoadAsync();
        return Created($"/api/inventory-workflows/delivery-schedules/{schedule.Id}", DeliveryView(schedule));
    }
    public sealed record DeliveryStatusInput(string Status, string? Note);
    [HttpPost("delivery-schedules/{id:guid}/status"), RequirePermission("Logistics.Manage")]
    public async Task<IActionResult> UpdateDeliveryStatus(Guid id, DeliveryStatusInput input)
    {
        var allowed = new[] { "Scheduled", "Preparing", "Dispatched", "SetupComplete", "Returned", "Cancelled" };
        if (!allowed.Contains(input.Status)) return BadRequest(new { message = "Unsupported delivery status." });
        var row = await db.DeliverySchedules.Include(x => x.Booking).Include(x => x.Items).ThenInclude(x => x.InventoryItem).FirstOrDefaultAsync(x => x.Id == id); if (row is null) return NotFound();
        if (row.Status is "Returned" or "Cancelled") return Conflict(new { message = "Closed delivery schedules cannot be changed." });
        if (input.Status == "Dispatched" && !row.Items.Any()) return Conflict(new { message = "Add allocated items before dispatching." });
        row.Status = input.Status; if (input.Status == "Returned") row.CompletedAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(input.Note)) row.Notes = string.IsNullOrWhiteSpace(row.Notes) ? input.Note.Trim() : row.Notes + "\n" + input.Note.Trim();
        if (input.Status == "Dispatched")
        {
            foreach (var line in row.Items) db.StockTransactions.Add(new StockTransaction { InventoryItemId = line.InventoryItemId, Type = "Dispatched", Quantity = line.Quantity, BookingId = row.BookingId, Reference = $"DEL-{row.Id.ToString("N")[..8].ToUpperInvariant()}", Notes = "Rental items dispatched; owned quantity retained until return inspection.", CreatedByUserId = UserId });
        }
        await db.SaveChangesAsync(); return Ok(DeliveryView(row));
    }
}
