using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;
namespace RajuTentHouse.API.Controllers;
[ApiController,Authorize,Route("api/quotations")]
public sealed class QuotationsController(AppDbContext db):ControllerBase {
 static readonly string[] Statuses=["Draft","Sent","Accepted","Rejected","Expired"];
 static void Calculate(Quotation q){
  List<QuoteLine>? lines;
  try { lines=JsonSerializer.Deserialize<List<QuoteLine>>(q.ItemsJson, new JsonSerializerOptions { PropertyNameCaseInsensitive=true }); }
  catch(JsonException) { throw new ArgumentException("Quotation line items are invalid JSON."); }
  if(lines is null || lines.Count==0 || lines.Any(x=>string.IsNullOrWhiteSpace(x.Description)||x.Amount<0)) throw new ArgumentException("Add at least one valid line item with a non-negative amount.");
  q.Subtotal=lines.Sum(x=>x.Amount);
  if(q.DiscountAmount>q.Subtotal) throw new ArgumentException("Discount cannot exceed subtotal.");
  q.TotalAmount=Math.Round((q.Subtotal-q.DiscountAmount)*(1+q.TaxPercent/100m),2);
 }
 private sealed record QuoteLine(string Description, decimal Amount);
 [HttpGet, RequirePermission("Quotations.View")] public async Task<IActionResult> Get([FromQuery]string? search,[FromQuery]string? status){var q=db.Quotations.AsNoTracking().AsQueryable();if(!string.IsNullOrWhiteSpace(search))q=q.Where(x=>x.CustomerName.Contains(search)||x.QuoteNumber.Contains(search)||x.Phone.Contains(search));if(!string.IsNullOrWhiteSpace(status))q=q.Where(x=>x.Status==status);return Ok(await q.OrderByDescending(x=>x.CreatedAtUtc).ToListAsync());}
 [HttpGet("{id:guid}"), RequirePermission("Quotations.View")] public async Task<IActionResult> GetById(Guid id){var x=await db.Quotations.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==id);return x is null?NotFound():Ok(x);}
 [HttpPost, RequirePermission("Quotations.Create")] public async Task<IActionResult> Create(Quotation input){if(input.Status != "Draft")return BadRequest(new{message="New quotations must start as Draft. Use the review workflow to send or accept them."});if(!Statuses.Contains(input.Status))return BadRequest(new{message="Invalid quotation status."});try{Calculate(input);}catch(ArgumentException e){return BadRequest(new{message=e.Message});}input.Id=Guid.NewGuid();input.QuoteNumber=$"RTH-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";input.CreatedAtUtc=input.UpdatedAtUtc=DateTime.UtcNow;db.Quotations.Add(input);await db.SaveChangesAsync();return CreatedAtAction(nameof(GetById),new{id=input.Id},input);}
 [HttpPut("{id:guid}"), RequirePermission("Quotations.Update")] public async Task<IActionResult> Update(Guid id,Quotation input){var x=await db.Quotations.FindAsync(id);if(x is null)return NotFound();if(!Statuses.Contains(input.Status))return BadRequest(new{message="Invalid quotation status."});if(x.Status == "Accepted")return Conflict(new{message="Accepted quotations are locked. Create a revised quotation instead of overwriting the approved amount."});if(input.Status == "Accepted" && !User.IsInRole("Owner") && !User.IsInRole("Admin") && !User.IsInRole("Manager"))return Forbid();var allowed = x.Status switch { "Draft" => new[]{"Draft","Sent","Rejected","Expired"}, "Sent" => new[]{"Sent","Accepted","Rejected","Expired"}, _ => new[]{x.Status} };if(!allowed.Contains(input.Status))return Conflict(new{message=$"Invalid quotation transition: {x.Status} -> {input.Status}."});try{Calculate(input);}catch(ArgumentException e){return BadRequest(new{message=e.Message});}x.CustomerName=input.CustomerName;x.Phone=input.Phone;x.Email=input.Email;x.EventType=input.EventType;x.EventDate=input.EventDate;x.Venue=input.Venue;x.Subtotal=input.Subtotal;x.DiscountAmount=input.DiscountAmount;x.TaxPercent=input.TaxPercent;x.TotalAmount=input.TotalAmount;x.Status=input.Status;x.ExpiresAt=input.ExpiresAt;x.ItemsJson=input.ItemsJson;x.Notes=input.Notes;x.BookingId=input.BookingId;x.UpdatedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();return Ok(x);}
 [HttpDelete("{id:guid}"),Authorize(Roles="Admin")] public async Task<IActionResult> Delete(Guid id){var x=await db.Quotations.FindAsync(id);if(x is null)return NotFound();db.Quotations.Remove(x);await db.SaveChangesAsync();return NoContent();}
}
