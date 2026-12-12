using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.DTOs;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/customers")]
public sealed class CustomersController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [RequirePermission("Customers.View")]
    public async Task<IActionResult> Get([FromQuery] string? search, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.Customers.AsNoTracking().AsQueryable();
        var term = search?.Trim();
        if (!string.IsNullOrWhiteSpace(term))
        {
            var digits = NormalizePhone(term);
            query = query.Where(x => x.FullName.Contains(term) || x.Phone.Contains(term) ||
                (x.Email != null && x.Email.Contains(term)) || (x.Address != null && x.Address.Contains(term)) ||
                (digits.Length > 0 && x.NormalizedPhone.Contains(digits)));
        }

        var total = await query.CountAsync(ct);
        var records = await query.OrderBy(x => x.FullName).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var items = records.Select(ToResponse).ToList();
        return Ok(new { items, total, page, pageSize, totalPages = (int)Math.Ceiling(total / (double)pageSize) });
    }

    [HttpGet("{id:guid}")]
    [RequirePermission("Customers.View")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return customer is null ? NotFound(new { message = "Customer not found." }) : Ok(ToResponse(customer));
    }

    [HttpPost]
    [RequirePermission("Customers.Create")]
    public async Task<IActionResult> Create([FromBody] CustomerUpsertRequest request, CancellationToken ct)
    {
        var fullName = request.FullName.Trim();
        if (fullName.Length < 2)
            return BadRequest(new { message = "Full name must contain at least 2 non-space characters." });
        var normalizedPhone = NormalizePhone(request.Phone);
        if (normalizedPhone.Length is < 7 or > 15)
            return BadRequest(new { message = "Enter a valid phone number containing 7 to 15 digits, including country code if applicable." });

        if (await db.Customers.AnyAsync(x => x.NormalizedPhone == normalizedPhone, ct))
            return Conflict(new { message = "A customer with this phone number already exists." });

        var now = DateTime.UtcNow;
        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            FullName = fullName,
            Phone = request.Phone.Trim(),
            NormalizedPhone = normalizedPhone,
            Email = NullIfEmpty(request.Email),
            NormalizedEmail = NormalizeEmail(request.Email),
            Address = NullIfEmpty(request.Address),
            Notes = NullIfEmpty(request.Notes),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.Customers.Add(customer);
        AddAuditEvent("customer.created", customer.Id, "action=create;fields=FullName,Phone,Email,Address,Notes");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        { return Conflict(new { message = "A customer with this phone number already exists." }); }
        return CreatedAtAction(nameof(GetById), new { id = customer.Id }, ToResponse(customer));
    }

    [HttpPut("{id:guid}")]
    [RequirePermission("Customers.Update")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CustomerUpsertRequest request, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (customer is null) return NotFound(new { message = "Customer not found." });

        var fullName = request.FullName.Trim();
        if (fullName.Length < 2)
            return BadRequest(new { message = "Full name must contain at least 2 non-space characters." });
        var normalizedPhone = NormalizePhone(request.Phone);
        if (normalizedPhone.Length is < 7 or > 15)
            return BadRequest(new { message = "Enter a valid phone number containing 7 to 15 digits, including country code if applicable." });
        if (await db.Customers.AnyAsync(x => x.Id != id && x.NormalizedPhone == normalizedPhone, ct))
            return Conflict(new { message = "Another customer with this phone number already exists." });

        customer.FullName = fullName;
        customer.Phone = request.Phone.Trim();
        customer.NormalizedPhone = normalizedPhone;
        customer.Email = NullIfEmpty(request.Email);
        customer.NormalizedEmail = NormalizeEmail(request.Email);
        customer.Address = NullIfEmpty(request.Address);
        customer.Notes = NullIfEmpty(request.Notes);
        customer.UpdatedAtUtc = DateTime.UtcNow;
        AddAuditEvent("customer.updated", customer.Id, "action=update;fields=FullName,Phone,Email,Address,Notes");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        { return Conflict(new { message = "Another customer with this phone number already exists." }); }
        return Ok(ToResponse(customer));
    }

    [HttpDelete("{id:guid}")]
    [RequirePermission("Customers.Delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (customer is null) return NotFound(new { message = "Customer not found." });
        db.Customers.Remove(customer);
        AddAuditEvent("customer.deleted", customer.Id, "action=delete;record=hard-delete");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private void AddAuditEvent(string eventType, Guid customerId, string details)
    {
        var userAgent = Request.Headers["User-Agent"].ToString();
        db.SecurityEvents.Add(new SecurityEvent
        {
            UserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"),
            EventType = eventType,
            Identifier = customerId.ToString(),
            Succeeded = true,
            IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = userAgent[..Math.Min(userAgent.Length, 512)],
            Details = details
        });
    }

    private static CustomerRecordResponse ToResponse(Customer x) =>
        new(x.Id, x.FullName, x.Phone, x.Email, x.Address, x.Notes, x.CreatedAtUtc, x.UpdatedAtUtc);

    private static string NormalizePhone(string? value)
    {
        var digits = new string((value ?? string.Empty).Where(char.IsDigit).ToArray());
        // Treat Indian local numbers, leading-zero numbers and +91 numbers as the same contact.
        if (digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal)) return digits[2..];
        if (digits.Length == 11 && digits.StartsWith('0')) return digits[1..];
        return digits;
    }
    private static string? NormalizeEmail(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
