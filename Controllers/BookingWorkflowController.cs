using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Route("api/booking-workflow"), Authorize]
public sealed class BookingWorkflowController(AppDbContext db, ILogger<BookingWorkflowController> logger) : ControllerBase
{
    private static readonly string[] EnquiryStates = ["New", "Contacted", "Quoted", "Lost"];
    private static readonly string[] EventStates = ["Scheduled", "Preparing", "Dispatched", "InProgress", "Completed"];

    public sealed record Requirement([Required] Guid InventoryItemId, [Range(1, 1000000)] int Quantity);
    public sealed record AvailabilityRequest([Required] DateTime EventStartUtc, [Required] DateTime EventEndUtc, [MinLength(1)] List<Requirement> Items);
    public sealed record ReadinessRequest(bool StaffingChecked, bool LogisticsChecked);
    public sealed record EnquiryStateRequest([Required] string State);
    public sealed record EventStateRequest([Required] string State, bool ReturnsVerified = false, bool DamagesRecorded = false, bool FinalPaymentChecked = false);

    [HttpGet("{bookingId:guid}/availability"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> CheckAvailability(Guid bookingId, [FromQuery] DateTime startUtc, [FromQuery] DateTime endUtc, CancellationToken ct)
    {
        if (endUtc <= startUtc) return BadRequest(new { message = "Event end must be later than event start." });
        var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        var existing = await db.BookingInventoryReservations.AsNoTracking()
            .Where(r => r.BookingId == bookingId && r.ReleasedAtUtc == null)
            .Select(r => new { r.InventoryItemId, r.Quantity }).ToListAsync(ct);
        var committed = await db.BookingInventoryReservations.AsNoTracking()
            .Where(r => r.BookingId != bookingId && r.ReleasedAtUtc == null && r.EventStartUtc < endUtc && r.EventEndUtc > startUtc &&
                db.Bookings.Any(b => b.Id == r.BookingId && b.Status == "Confirmed"))
            .GroupBy(r => r.InventoryItemId).Select(g => new { Id = g.Key, Quantity = g.Sum(r => r.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        var result = await db.InventoryItems.AsNoTracking().Where(i => i.IsActive).Select(i => new {
            i.Id, i.Name, i.QuantityTotal, i.QuantityDamaged,
            ExistingForThisBooking = existing.Where(r => r.InventoryItemId == i.Id).Select(r => (int?)r.Quantity).FirstOrDefault() ?? 0,
            Committed = committed.ContainsKey(i.Id) ? committed[i.Id] : 0
        }).ToListAsync(ct);
        return Ok(new { bookingId, startUtc, endUtc, items = result.Select(i => new { i.Id, i.Name, total = i.QuantityTotal, damaged = i.QuantityDamaged, committed = i.Committed, available = Math.Max(0, i.QuantityTotal - i.QuantityDamaged - i.Committed + i.ExistingForThisBooking) }) });
    }

    [HttpPost("{bookingId:guid}/availability-check"), RequirePermission("Bookings.Update")]
    public async Task<IActionResult> SaveAvailabilityCheck(Guid bookingId, AvailabilityRequest request, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
        if (request.EventEndUtc <= request.EventStartUtc || request.EventStartUtc < DateTime.UtcNow.AddMinutes(-5)) return BadRequest(new { message = "Provide a valid future event range." });
        if (request.Items is null || request.Items.Count == 0 || request.Items.Any(i => i.InventoryItemId == Guid.Empty || i.Quantity < 1) || request.Items.GroupBy(i => i.InventoryItemId).Any(g => g.Count() > 1)) return BadRequest(new { message = "Select unique inventory items and positive quantities." });
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (booking.Status is "Confirmed" or "Cancelled" or "Completed") return Conflict(new { message = "Only an unconfirmed booking can be availability-checked." });
        if (booking.EventDate.Date < request.EventStartUtc.Date || booking.EventDate.Date > request.EventEndUtc.Date) return BadRequest(new { message = "The rental date range must include the booking's event date." });
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var requestedIds = request.Items.Select(x => x.InventoryItemId).ToArray();
        var stock = await db.InventoryItems.Where(i => requestedIds.Contains(i.Id) && i.IsActive).ToDictionaryAsync(i => i.Id, ct);
        if (stock.Count != requestedIds.Length) return BadRequest(new { message = "One or more inventory items are unavailable or inactive." });
        var committed = await db.BookingInventoryReservations.Where(r => r.BookingId != bookingId && r.ReleasedAtUtc == null && r.EventStartUtc < request.EventEndUtc && r.EventEndUtc > request.EventStartUtc && db.Bookings.Any(b => b.Id == r.BookingId && b.Status == "Confirmed") && requestedIds.Contains(r.InventoryItemId))
            .GroupBy(r => r.InventoryItemId).Select(g => new { Id = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        var conflicts = request.Items.Where(r => stock[r.InventoryItemId].QuantityTotal - stock[r.InventoryItemId].QuantityDamaged - committed.GetValueOrDefault(r.InventoryItemId) < r.Quantity)
            .Select(r => new { item = stock[r.InventoryItemId].Name, requested = r.Quantity, available = Math.Max(0, stock[r.InventoryItemId].QuantityTotal - stock[r.InventoryItemId].QuantityDamaged - committed.GetValueOrDefault(r.InventoryItemId)) }).ToList();
        var venueConflict = await db.Bookings.AnyAsync(b => b.Id != bookingId && b.Status == "Confirmed" && b.EventDate.Date == booking.EventDate.Date && b.Venue.ToLower() == booking.Venue.ToLower(), ct);
        if (conflicts.Count > 0 || venueConflict)
        {
            booking.AvailabilityChecked = false; booking.AvailabilityCheckedAtUtc = null; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Conflict(new { message = venueConflict ? "Venue/date conflict. Choose another venue or date." : "Insufficient stock for this date range.", conflicts });
        }
        booking.AvailabilityChecked = true; booking.AvailabilityCheckedAtUtc = DateTime.UtcNow; booking.UpdatedAtUtc = DateTime.UtcNow;
        // Persist the exact requested lines as released/provisional rows. They do not reserve stock until booking is confirmed.
        var oldDraftLines = await db.BookingInventoryReservations.Where(r => r.BookingId == bookingId && r.ReleasedAtUtc != null).ToListAsync(ct);
        foreach (var row in oldDraftLines) db.BookingInventoryReservations.Remove(row);
        foreach (var req in request.Items)
            db.BookingInventoryReservations.Add(new BookingInventoryReservation { BookingId = bookingId, InventoryItemId = req.InventoryItemId, Quantity = req.Quantity, EventStartUtc = request.EventStartUtc, EventEndUtc = request.EventEndUtc, ReleasedAtUtc = DateTime.UtcNow, CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty });
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Ok(new { message = "Availability checked. Stock is not reserved until confirmation.", availabilityChecked = true, staffingAndLogisticsMustBeCheckedSeparately = true });
    
        });
    }

    [HttpPut("{bookingId:guid}/readiness"), RequirePermission("Bookings.Update")]
    public async Task<IActionResult> SetReadiness(Guid bookingId, ReadinessRequest request, CancellationToken ct)
    {
        if (!User.IsInRole("Owner") && !User.IsInRole("Admin") && !User.IsInRole("Manager") && !User.HasClaim(PermissionCatalog.ClaimType, "Logistics.Manage")) return Forbid();
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (booking.Status is "Cancelled" or "Completed") return Conflict(new { message = "This booking is closed." });
        booking.StaffingChecked = request.StaffingChecked; booking.LogisticsChecked = request.LogisticsChecked; booking.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        db.SecurityEvents.Add(new SecurityEvent { UserId = User.FindFirstValue(ClaimTypes.NameIdentifier), EventType = "booking.readiness_updated", Succeeded = true, Details = $"booking={bookingId}; staffing={request.StaffingChecked}; logistics={request.LogisticsChecked}", IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers.UserAgent.ToString(), CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return Ok(new { booking.StaffingChecked, booking.LogisticsChecked });
    }

    [HttpPost("{bookingId:guid}/confirm"), RequirePermission("Bookings.Update")]
    public async Task<IActionResult> Confirm(Guid bookingId, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
        if (!User.IsInRole("Owner") && !User.IsInRole("Admin") && !User.IsInRole("Manager")) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (booking.Status == "Confirmed") return Conflict(new { message = "Booking is already confirmed." });
        if (booking.Status is "Cancelled" or "Completed") return Conflict(new { message = "Cancelled or completed bookings cannot be confirmed." });
        if (!booking.AvailabilityChecked || !booking.StaffingChecked || !booking.LogisticsChecked) return Conflict(new { message = "Confirmation requires a successful availability check and manager confirmation of staffing and logistics." });
        var acceptedQuote = await db.Quotations.Where(q => q.BookingId == bookingId && q.Status == "Accepted" && (q.ExpiresAt == null || q.ExpiresAt >= DateTime.UtcNow)).OrderByDescending(q => q.UpdatedAtUtc).FirstOrDefaultAsync(ct);
        if (acceptedQuote is null) return Conflict(new { message = "An accepted, unexpired quotation linked to this booking is required before confirmation." });
        if (acceptedQuote.EventDate.Date != booking.EventDate.Date || !string.Equals(acceptedQuote.Venue.Trim(), booking.Venue.Trim(), StringComparison.OrdinalIgnoreCase)) return Conflict(new { message = "The accepted quotation event date and venue must match the booking." });
        var draft = await db.BookingInventoryReservations.Where(r => r.BookingId == bookingId && r.ReleasedAtUtc != null).ToListAsync(ct);
        if (draft.Count == 0) return Conflict(new { message = "Run availability check with required inventory items before confirming." });
        var start = draft.Min(x => x.EventStartUtc); var end = draft.Max(x => x.EventEndUtc);
        var itemIds = draft.Select(x => x.InventoryItemId).ToArray();
        var committed = await db.BookingInventoryReservations.Where(r => r.BookingId != bookingId && r.ReleasedAtUtc == null && r.EventStartUtc < end && r.EventEndUtc > start && itemIds.Contains(r.InventoryItemId) && db.Bookings.Any(b => b.Id == r.BookingId && b.Status == "Confirmed"))
            .GroupBy(r => r.InventoryItemId).Select(g => new { Id = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        var stock = await db.InventoryItems.Where(i => itemIds.Contains(i.Id) && i.IsActive).ToDictionaryAsync(i => i.Id, ct);
        var conflicts = draft.Where(r => !stock.ContainsKey(r.InventoryItemId) || stock[r.InventoryItemId].QuantityTotal - stock[r.InventoryItemId].QuantityDamaged - committed.GetValueOrDefault(r.InventoryItemId) < r.Quantity).ToList();
        if (conflicts.Count > 0) return Conflict(new { message = "Stock changed after the availability check. Recheck availability before confirmation." });
        if (await db.Bookings.AnyAsync(b => b.Id != bookingId && b.Status == "Confirmed" && b.EventDate.Date == booking.EventDate.Date && b.Venue.ToLower() == booking.Venue.ToLower(), ct)) return Conflict(new { message = "Venue/date conflict. Recheck before confirmation." });
        foreach (var row in draft) row.ReleasedAtUtc = null; // atomically turn provisional lines into stock commitments
        booking.EstimatedAmount = acceptedQuote.TotalAmount; // server-calculated accepted quotation is authoritative
        if (booking.AdvancePaid > booking.EstimatedAmount) return Conflict(new { message = "The recorded advance exceeds the accepted quotation total; reconcile the payment ledger before confirming." });
        booking.Status = "Confirmed"; booking.EnquiryState = "Quoted"; booking.ConfirmedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier); booking.ConfirmedAtUtc = DateTime.UtcNow; booking.UpdatedAtUtc = DateTime.UtcNow;
        db.SecurityEvents.Add(new SecurityEvent { UserId = booking.ConfirmedByUserId, EventType = "booking.confirmed", Succeeded = true, Details = $"booking={booking.Id}; reservations={draft.Count}", IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers.UserAgent.ToString(), CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Ok(new { booking.Id, booking.Status, booking.EventState, booking.ConfirmedAtUtc, reservations = draft.Count });
    
        });
    }

    [HttpPut("{bookingId:guid}/enquiry-state"), RequirePermission("Bookings.Update")]
    public async Task<IActionResult> SetEnquiryState(Guid bookingId, EnquiryStateRequest request, CancellationToken ct)
    {
        if (!EnquiryStates.Contains(request.State)) return BadRequest(new { message = "Invalid enquiry state.", allowed = EnquiryStates });
        if (request.State == "Lost" && !User.IsInRole("Owner") && !User.IsInRole("Admin") && !User.HasClaim(PermissionCatalog.ClaimType, "Bookings.Cancel")) return Forbid();
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (booking.Status == "Confirmed" || booking.Status == "Completed") return Conflict(new { message = "A confirmed/completed booking cannot return to enquiry state." });
        booking.EnquiryState = request.State; booking.UpdatedAtUtc = DateTime.UtcNow;
        if (request.State == "Lost") { booking.Status = "Cancelled"; await ReleaseReservations(bookingId, ct); }
        await db.SaveChangesAsync(ct);
        return Ok(new { booking.Id, booking.EnquiryState, booking.Status });
    }

    [HttpPut("{bookingId:guid}/event-state"), RequirePermission("Events.Manage")]
    public async Task<IActionResult> SetEventState(Guid bookingId, EventStateRequest request, CancellationToken ct)
    {
        if (!EventStates.Contains(request.State)) return BadRequest(new { message = "Invalid event state.", allowed = EventStates });
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (booking.Status != "Confirmed") return Conflict(new { message = "Only confirmed bookings can move through event execution." });
        var allowed = booking.EventState switch { "Scheduled" => new[] { "Preparing" }, "Preparing" => new[] { "Dispatched" }, "Dispatched" => new[] { "InProgress" }, "InProgress" => new[] { "Completed" }, _ => Array.Empty<string>() };
        if (request.State != booking.EventState && !allowed.Contains(request.State)) return Conflict(new { message = $"Invalid event transition: {booking.EventState} -> {request.State}." });
        if (request.State == "Completed" && !(request.ReturnsVerified && request.DamagesRecorded && request.FinalPaymentChecked)) return Conflict(new { message = "Before completion, verify returns, record damage, and check final payment." });
        if (request.State == "Completed" && booking.AdvancePaid < booking.EstimatedAmount) return Conflict(new { message = "The event cannot be completed while a balance remains due. Record the final payment or an authorized adjustment first.", amountDue = booking.EstimatedAmount - booking.AdvancePaid });
        booking.EventState = request.State; booking.UpdatedAtUtc = DateTime.UtcNow;
        if (request.State == "Completed") { booking.CompletedAtUtc = DateTime.UtcNow; booking.Status = "Completed"; await ReleaseReservations(bookingId, ct); }
        db.SecurityEvents.Add(new SecurityEvent { UserId = User.FindFirstValue(ClaimTypes.NameIdentifier), EventType = "booking.event_state_changed", Succeeded = true, Details = $"booking={bookingId}; state={request.State}; returnsVerified={request.ReturnsVerified}; damagesRecorded={request.DamagesRecorded}; finalPaymentChecked={request.FinalPaymentChecked}", IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers.UserAgent.ToString(), CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return Ok(new { booking.Id, booking.Status, booking.EventState, booking.CompletedAtUtc });
    }

    [HttpPost("{bookingId:guid}/cancel"), RequirePermission("Bookings.Cancel")]
    public async Task<IActionResult> Cancel(Guid bookingId, CancellationToken ct)
    {
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (booking.Status == "Completed") return Conflict(new { message = "Completed financial/event records cannot be cancelled. Use an approved adjustment workflow." });
        if (booking.Status == "Cancelled") return Ok(new { message = "Booking already cancelled." });
        booking.Status = "Cancelled"; booking.UpdatedAtUtc = DateTime.UtcNow;
        await ReleaseReservations(bookingId, ct);
        db.SecurityEvents.Add(new SecurityEvent { UserId = User.FindFirstValue(ClaimTypes.NameIdentifier), EventType = "booking.cancelled", Succeeded = true, Details = $"booking={bookingId}; refund policy must be evaluated separately", IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers.UserAgent.ToString(), CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return Ok(new { booking.Id, booking.Status, message = "Booking cancelled and stock commitments released. Apply the configured cancellation/refund policy separately." });
    }

    private async Task ReleaseReservations(Guid bookingId, CancellationToken ct)
    {
        var rows = await db.BookingInventoryReservations.Where(r => r.BookingId == bookingId && r.ReleasedAtUtc == null).ToListAsync(ct);
        foreach (var row in rows) row.ReleasedAtUtc = DateTime.UtcNow;
    }
}
