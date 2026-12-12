using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/payments")]
public sealed class PaymentsController(AppDbContext db, IConfiguration configuration) : ControllerBase
{
    public sealed record CreateRefundRequest(decimal Amount, string Reason, string Method = "Cash", string? Reference = null);

    [HttpGet("{paymentId:guid}/refunds"), RequirePermission("Payments.View")]
    public async Task<IActionResult> GetRefunds(Guid paymentId, CancellationToken ct)
    {
        if (!await db.Payments.AnyAsync(p => p.Id == paymentId, ct)) return NotFound(new { message = "Payment not found." });
        var refunds = await db.PaymentRefunds.AsNoTracking().Where(r => r.PaymentId == paymentId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => new { r.Id, r.PaymentId, r.BookingId, r.Amount, r.Reason, r.Method, r.Reference, r.ProcessedBy, r.CreatedAtUtc }).ToListAsync(ct);
        return Ok(refunds);
    }

    [HttpPost("{paymentId:guid}/refunds"), RequirePermission("Payments.Refund")]
    public async Task<IActionResult> CreateRefund(Guid paymentId, [FromBody] CreateRefundRequest request, CancellationToken ct)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
        var refundAmount = decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        if (refundAmount <= 0 || refundAmount > 99_999_999m) return BadRequest(new { message = "Refund amount must be at least 0.01 and within the supported limit." });
        if (!User.IsInRole("Admin") && !User.IsInRole("Owner"))
        {
            var maxRefund = configuration.GetValue<decimal?>("Finance:MaxRefundAmount") ?? 10000m;
            if (refundAmount > maxRefund) return Forbid();
        }
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500) return BadRequest(new { message = "A refund reason of up to 500 characters is required." });
        if (string.IsNullOrWhiteSpace(request.Method) || request.Method.Trim().Length > 40 || request.Reference?.Length > 120) return BadRequest(new { message = "Refund method or reference is invalid." });

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var payment = await db.Payments.Include(p => p.Booking).SingleOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null || payment.Booking is null) return NotFound(new { message = "Payment not found." });
        var alreadyRefunded = await db.PaymentRefunds.Where(r => r.PaymentId == paymentId).SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;
        var refundable = payment.Amount - alreadyRefunded;
        if (refundAmount > refundable) return Conflict(new { message = "Refund exceeds the remaining refundable amount.", remainingRefundable = refundable });

        var refund = new PaymentRefund
        {
            PaymentId = payment.Id, BookingId = payment.BookingId, Amount = refundAmount,
            Reason = request.Reason.Trim(), Method = request.Method.Trim(), Reference = request.Reference?.Trim(),
            ProcessedBy = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown", CreatedAtUtc = DateTime.UtcNow
        };
        db.PaymentRefunds.Add(refund);
        payment.Booking.AdvancePaid = Math.Max(0m, payment.Booking.AdvancePaid - refund.Amount);
        payment.Booking.UpdatedAtUtc = DateTime.UtcNow;
        db.SecurityEvents.Add(new SecurityEvent
        {
            UserId = User.FindFirstValue(ClaimTypes.NameIdentifier), EventType = "finance.payment_refund_recorded", Succeeded = true,
            IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers["User-Agent"].ToString()[..Math.Min(Request.Headers["User-Agent"].ToString().Length, 512)],
            Details = $"payment={payment.Id}; booking={payment.BookingId}; refund={refund.Id}; amount={refund.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Created($"/api/payments/{payment.Id}/refunds/{refund.Id}", new { refund.Id, refund.PaymentId, refund.BookingId, refund.Amount, refund.Reason, refund.Method, refund.Reference, refund.ProcessedBy, refund.CreatedAtUtc, remainingRefundable = refundable - refund.Amount });
    
        });
    }
}
