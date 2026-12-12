using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data; using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/dashboard")]
public sealed class DashboardController(AppDbContext db) : ControllerBase
{
    [HttpGet("summary"), RequirePermission("Dashboard.View")]
    public async Task<IActionResult> Summary()
    {
        var canViewFinancial = User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(PermissionCatalog.ClaimType, "Reports.Financial") || User.HasClaim(PermissionCatalog.ClaimType, "Income.View");
        var today = DateTime.Today;
        var bookings = db.Bookings.AsNoTracking();
        var total = await bookings.CountAsync();
        var pending = await bookings.CountAsync(b => b.Status == "Pending");
        var confirmed = await bookings.CountAsync(b => b.Status == "Confirmed");
        var upcoming = await bookings.CountAsync(b => b.EventDate >= today && b.Status == "Confirmed");
        var revenue = await bookings.SumAsync(b => (decimal?)b.AdvancePaid) ?? 0m;
        var outstanding = await bookings.Where(b => b.Status != "Cancelled" && b.Status != "Completed").SumAsync(b => (decimal?)(b.EstimatedAmount - b.AdvancePaid)) ?? 0m;
        var nextEvents = await bookings.Where(b => b.EventDate >= today && b.Status != "Cancelled").OrderBy(b => b.EventDate).Take(6)
            .Select(b => new { b.Id, b.CustomerName, b.EventType, b.EventDate, b.Venue, b.Status, EstimatedAmount = canViewFinancial ? b.EstimatedAmount : (decimal?)null, AdvancePaid = canViewFinancial ? b.AdvancePaid : (decimal?)null }).ToListAsync();
        return Ok(new { totalBookings = total, pendingBookings = pending, confirmedBookings = confirmed, upcomingEvents = upcoming, totalPaymentsReceived = canViewFinancial ? revenue : (decimal?)null, outstandingAmount = canViewFinancial ? outstanding : (decimal?)null, nextEvents });
    }
}
