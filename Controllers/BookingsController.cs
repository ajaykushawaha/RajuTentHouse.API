using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.DTOs;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;
using System.Security.Claims;

namespace RajuTentHouse.API.Controllers;

[ApiController, Route("api/bookings")]
public sealed class BookingsController(AppDbContext db) : ControllerBase
{
    private static readonly string[] Statuses = ["Pending", "Confirmed", "Completed", "Cancelled"];
    private BookingResponse Map(Booking b, bool publicEnquiry = false)
    {
        var canViewFinancial = publicEnquiry || User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Bookings.ViewFinancial") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Reports.Financial");
        return new BookingResponse(b.Id, b.CustomerName, b.Phone, b.Email, b.EventType, b.EventDate, b.Venue, b.GuestCount, b.Requirements, canViewFinancial ? b.EstimatedAmount : null, canViewFinancial ? b.AdvancePaid : null, canViewFinancial ? b.BalanceDue : null, b.Status, b.CreatedAtUtc);
    }

    [AllowAnonymous, HttpPost("enquiry")]
    public async Task<ActionResult<BookingResponse>> Enquiry(CreateBookingRequest request)
    {
        if (request.EventDate.Date < DateTime.Today) return BadRequest(new { message = "Event date cannot be in the past." });
        var booking = new Booking { CustomerName = request.CustomerName.Trim(), Phone = request.Phone.Trim(), Email = request.Email?.Trim(), EventType = request.EventType.Trim(), EventDate = request.EventDate, Venue = request.Venue.Trim(), GuestCount = request.GuestCount, Requirements = request.Requirements?.Trim(), EstimatedAmount = request.EstimatedAmount, Status = "Pending" };
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetById), new { id = booking.Id }, Map(booking, publicEnquiry: true));
    }

    [Authorize, RajuTentHouse.API.Security.RequirePermission("Bookings.Create"), HttpPost]
    public async Task<ActionResult<BookingResponse>> CreateInternal(CreateBookingRequest request)
    {
        if (request.EventDate.Date < DateTime.Today) return BadRequest(new { message = "Event date cannot be in the past." });
        var booking = new Booking { CustomerName = request.CustomerName.Trim(), Phone = request.Phone.Trim(), Email = request.Email?.Trim(), EventType = request.EventType.Trim(), EventDate = request.EventDate, Venue = request.Venue.Trim(), GuestCount = request.GuestCount, Requirements = request.Requirements?.Trim(), EstimatedAmount = request.EstimatedAmount, Status = "Pending" };
        db.Bookings.Add(booking); await db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetById), new { id = booking.Id }, Map(booking));
    }

    [Authorize, RequirePermission("Bookings.View"), HttpGet]
    public async Task<ActionResult<IEnumerable<BookingResponse>>> GetAll([FromQuery] string? status, [FromQuery] string? search, [FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var query = db.Bookings.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(b => b.Status == status);
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(b => b.CustomerName.Contains(search) || b.Phone.Contains(search) || b.EventType.Contains(search));
        if (from.HasValue) query = query.Where(b => b.EventDate >= from.Value);
        if (to.HasValue) query = query.Where(b => b.EventDate < to.Value.AddDays(1));
        var canViewFinancial = User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Bookings.ViewFinancial") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Reports.Financial");
        var data = await query.OrderBy(b => b.EventDate).Select(b => new BookingResponse(b.Id, b.CustomerName, b.Phone, b.Email, b.EventType, b.EventDate, b.Venue, b.GuestCount, b.Requirements, canViewFinancial ? b.EstimatedAmount : null, canViewFinancial ? b.AdvancePaid : null, canViewFinancial ? b.EstimatedAmount - b.AdvancePaid : null, b.Status, b.CreatedAtUtc)).ToListAsync();
        return Ok(data);
    }

    [Authorize, RequirePermission("Bookings.View"), HttpGet("{id:guid}")]
    public async Task<ActionResult<BookingResponse>> GetById(Guid id)
    {
        var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
        return booking is null ? NotFound(new { message = "Booking not found." }) : Ok(Map(booking));
    }

    [Authorize, RequirePermission("Bookings.Update"), HttpPut("{id:guid}")]
    public async Task<ActionResult<BookingResponse>> Update(Guid id, UpdateBookingRequest request)
    {
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == id);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        if (request.Status == "Cancelled" && !User.IsInRole("Admin") && !User.IsInRole("Owner") && !User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Bookings.Cancel")) return Forbid();
        if (!Statuses.Contains(request.Status)) return BadRequest(new { message = "Invalid booking status." });
        if (request.Status != booking.Status)
            return Conflict(new { message = "Booking state transitions must use the guarded booking-workflow endpoints." });
        if (booking.Status == "Completed") return Conflict(new { message = "Completed booking records are locked. Use an approved adjustment workflow for corrections." });
        if (booking.Status == "Confirmed" && (booking.EventDate.Date != request.EventDate.Date || !string.Equals(booking.Venue, request.Venue.Trim(), StringComparison.OrdinalIgnoreCase)))
            return Conflict(new { message = "A confirmed booking cannot be rescheduled through ordinary edit. Use an authorized rescheduling workflow." });
        if (booking.Status == "Confirmed" && (User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Bookings.ViewFinancial")) && (request.EstimatedAmount != booking.EstimatedAmount || request.AdvancePaid != booking.AdvancePaid))
            return Conflict(new { message = "Financial values for a confirmed booking are locked. Record a payment, refund, or approved adjustment instead." });
        if (request.EventDate.Date < DateTime.Today && request.Status != "Completed" && request.Status != "Cancelled") return BadRequest(new { message = "Event date cannot be in the past for an active booking." });
        var canEditFinancial = User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(RajuTentHouse.API.Security.PermissionCatalog.ClaimType, "Bookings.ViewFinancial");
        var paid = await db.Payments.Where(p => p.BookingId == id).SumAsync(p => (decimal?)p.Amount) ?? 0m;
        if (canEditFinancial && request.AdvancePaid < paid) return BadRequest(new { message = "Advance paid cannot be less than recorded payments." });
        if (canEditFinancial && request.AdvancePaid > request.EstimatedAmount) return BadRequest(new { message = "Advance paid cannot exceed the estimated amount." });
        // Only confirmed bookings block the same venue/date. Public enquiries remain pending and do not reserve stock.
        if (request.Status == "Confirmed" && await db.Bookings.AnyAsync(b => b.Id != id && b.Status == "Confirmed" && b.EventDate.Date == request.EventDate.Date && b.Venue.ToLower() == request.Venue.Trim().ToLower()))
            return Conflict(new { message = "This venue already has a confirmed booking for the selected date. Check availability before confirming." });
        var eventDetailsChanged = booking.EventDate.Date != request.EventDate.Date || !string.Equals(booking.Venue, request.Venue.Trim(), StringComparison.OrdinalIgnoreCase);
        booking.CustomerName = request.CustomerName.Trim(); booking.Phone = request.Phone.Trim(); booking.Email = request.Email?.Trim(); booking.EventType = request.EventType.Trim(); booking.EventDate = request.EventDate; booking.Venue = request.Venue.Trim(); booking.GuestCount = request.GuestCount; booking.Requirements = request.Requirements?.Trim(); if (canEditFinancial) { booking.EstimatedAmount = request.EstimatedAmount; booking.AdvancePaid = request.AdvancePaid; } booking.Status = request.Status; booking.UpdatedAtUtc = DateTime.UtcNow;
        if (eventDetailsChanged) { booking.AvailabilityChecked = false; booking.AvailabilityCheckedAtUtc = null; booking.StaffingChecked = false; booking.LogisticsChecked = false; }
        await db.SaveChangesAsync();
        return Ok(Map(booking));
    }

    [Authorize, RequirePermission("Payments.Create"), HttpPost("{id:guid}/payments")]
    public async Task<ActionResult<PaymentResponse>> AddPayment(Guid id, CreatePaymentRequest request)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<ActionResult<PaymentResponse>>(async () =>
        {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == id);
        if (booking is null) return NotFound(new { message = "Booking not found." });
        var alreadyPaid = booking.AdvancePaid;
        if (alreadyPaid + request.Amount > booking.EstimatedAmount) return BadRequest(new { message = "Payment exceeds the remaining balance." });
        var payment = new Payment { BookingId = id, Amount = request.Amount, Method = request.Method, Reference = request.Reference?.Trim(), Notes = request.Notes?.Trim(), RecordedBy = User.FindFirstValue(ClaimTypes.Name) ?? User.Identity?.Name };
        db.Payments.Add(payment);
        booking.AdvancePaid = alreadyPaid + request.Amount;
        booking.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Created($"/api/bookings/{id}/payments/{payment.Id}", new PaymentResponse(payment.Id, id, payment.Amount, payment.Method, payment.Reference, payment.Notes, payment.PaidAtUtc, payment.RecordedBy));
    
        });
    }

    [Authorize, RequirePermission("Payments.View"), HttpGet("{id:guid}/payments")]
    public async Task<ActionResult<IEnumerable<PaymentResponse>>> GetPayments(Guid id)
    {
        if (!await db.Bookings.AnyAsync(b => b.Id == id)) return NotFound(new { message = "Booking not found." });
        return Ok(await db.Payments.AsNoTracking().Where(p => p.BookingId == id).OrderByDescending(p => p.PaidAtUtc).Select(p => new PaymentResponse(p.Id, p.BookingId, p.Amount, p.Method, p.Reference, p.Notes, p.PaidAtUtc, p.RecordedBy)).ToListAsync());
    }
}
