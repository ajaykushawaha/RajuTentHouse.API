using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;
namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/inventory")]
public sealed class InventoryController(AppDbContext db, IWebHostEnvironment environment) : ControllerBase
{
    private static readonly string[] AllowedCategories = ["Tent & Canopy", "Chair & Table", "Sofa & Furniture", "Decoration & Stage", "Lighting & Electrical", "Sound System & DJ", "Catering Equipment", "Crockery & Utensils", "Generator & Power", "Poles, Pipes & Structures", "Flooring & Carpet", "Cooling & Fans", "Pots, Pans & Cooking Equipment", "Buffet & Serving Equipment", "Heating Equipment", "Washrooms & Sanitation", "Transport & Logistics", "Labour & Setup Services", "Tools & Accessories", "Other"];

    [HttpGet, RequirePermission("Inventory.View")]
    public async Task<IActionResult> Get([FromQuery] string? search, [FromQuery] string? category, [FromQuery] bool includeArchived = false)
    {
        var q = db.InventoryItems.AsNoTracking().AsQueryable();
        if (!includeArchived) q = q.Where(x => x.ArchivedAtUtc == null);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => x.Name.Contains(search) || x.Category.Contains(search) || (x.Sku != null && x.Sku.Contains(search)));
        if (!string.IsNullOrWhiteSpace(category) && category != "All") q = q.Where(x => x.Category == category);
        return Ok(await q.OrderBy(x => x.Category).ThenBy(x => x.Name).ToListAsync());
    }

    [HttpGet("categories"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Categories() {
        var categories = await db.InventoryCategories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name).Select(x => x.Name).ToListAsync();
        return Ok(categories.Count > 0 ? categories : AllowedCategories);
    }

    [HttpPost, RequirePermission("Inventory.Create")]
    public async Task<IActionResult> Create([FromBody] InventoryItem input)
    {
        var validation = ValidateItem(input); if (validation is not null) return BadRequest(new { message = validation });
        if (!await CategoryExists(input.Category)) return BadRequest(new { message = "Select an active inventory category from the category register." });
        if (!string.IsNullOrWhiteSpace(input.Sku) && await db.InventoryItems.AnyAsync(x => x.Sku == input.Sku && x.ArchivedAtUtc == null)) return Conflict(new { message = "This SKU / item code already exists." });
        input.Id = Guid.NewGuid(); input.UpdatedAtUtc = DateTime.UtcNow; input.ArchivedAtUtc = null;
        input.Name = input.Name.Trim(); input.Category = input.Category.Trim(); input.Sku = string.IsNullOrWhiteSpace(input.Sku) ? null : input.Sku.Trim();
        db.InventoryItems.Add(input); await db.SaveChangesAsync();
        return Created($"/api/inventory/{input.Id}", input);
    }

    [HttpPut("{id:guid}"), RequirePermission("Inventory.Update")]
    public async Task<IActionResult> Update(Guid id, [FromBody] InventoryItem input)
    {
        var validation = ValidateItem(input); if (validation is not null) return BadRequest(new { message = validation });
        if (!await CategoryExists(input.Category)) return BadRequest(new { message = "Select an active inventory category from the category register." });
        var x = await db.InventoryItems.FindAsync(id); if (x is null || x.ArchivedAtUtc is not null) return NotFound();
        if (!string.IsNullOrWhiteSpace(input.Sku) && await db.InventoryItems.AnyAsync(y => y.Id != id && y.Sku == input.Sku && y.ArchivedAtUtc == null)) return Conflict(new { message = "This SKU / item code already exists." });
        var stockChanged = x.QuantityTotal != input.QuantityTotal || x.QuantityDamaged != input.QuantityDamaged;
        if (stockChanged && !HasPermission("Inventory.AdjustStock")) return Forbid();
        x.Name=input.Name.Trim(); x.Category=input.Category.Trim(); x.Sku=string.IsNullOrWhiteSpace(input.Sku)?null:input.Sku.Trim();
        x.QuantityTotal=input.QuantityTotal; x.QuantityDamaged=input.QuantityDamaged; x.RentalPrice=input.RentalPrice; x.PurchaseCost=input.PurchaseCost; x.SecurityDeposit=input.SecurityDeposit; x.MinimumStockLevel=input.MinimumStockLevel;
        x.Unit=input.Unit; x.Condition=input.Condition; x.StorageLocation=input.StorageLocation; x.Notes=input.Notes; x.IsActive=input.IsActive; x.UpdatedAtUtc=DateTime.UtcNow;
        await db.SaveChangesAsync(); return Ok(x);
    }

    [HttpGet("{id:guid}/images"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> GetImages(Guid id) {
        if (!await db.InventoryItems.AnyAsync(x => x.Id == id)) return NotFound();
        return Ok(await db.InventoryImages.AsNoTracking().Where(x => x.InventoryItemId == id).OrderByDescending(x => x.UploadedAtUtc).ToListAsync());
    }

    [HttpPost("{id:guid}/image"), RequirePermission("Inventory.Update")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<IActionResult> UploadImage(Guid id, IFormFile file)
    {
        var item = await db.InventoryItems.FindAsync(id); if (item is null || item.ArchivedAtUtc is not null) return NotFound();
        if (file is null || file.Length == 0) return BadRequest(new { message = "Choose an image file." });
        if (file.Length > 5 * 1024 * 1024) return BadRequest(new { message = "Image must be 5 MB or smaller." });
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        var allowed = new Dictionary<string, byte[][]> { [".jpg"]=[[0xFF,0xD8,0xFF]], [".jpeg"]=[[0xFF,0xD8,0xFF]], [".png"]=[[0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A]], [".webp"]=[[0x52,0x49,0x46,0x46]] };
        if (!allowed.TryGetValue(ext, out var signatures)) return BadRequest(new { message = "Only JPG, PNG or WebP images are allowed." });
        await using var stream = file.OpenReadStream(); var header = new byte[12]; var read = await stream.ReadAsync(header);
        var signatureValid = signatures.Any(sig => read >= sig.Length && header.Take(sig.Length).SequenceEqual(sig));
        if (ext == ".webp") signatureValid = signatureValid && read >= 12 && System.Text.Encoding.ASCII.GetString(header, 8, 4) == "WEBP";
        if (!signatureValid) return BadRequest(new { message = "The uploaded file is not a valid image of the selected type." });
        var webRoot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        var folder = Path.Combine(webRoot, "uploads", "inventory"); Directory.CreateDirectory(folder);
        var fileName = $"{Guid.NewGuid():N}{ext}"; var path = Path.Combine(folder, fileName);
        await using (var output = System.IO.File.Create(path)) { stream.Position = 0; await stream.CopyToAsync(output); }
        var oldUrl = item.ImageUrl; item.ImageUrl = $"/uploads/inventory/{fileName}"; item.UpdatedAtUtc = DateTime.UtcNow;
        db.InventoryImages.Add(new InventoryImage { InventoryItemId = item.Id, StoragePath = item.ImageUrl, OriginalFileName = Path.GetFileName(file.FileName)[..Math.Min(Path.GetFileName(file.FileName).Length, 120)], ContentType = ext is ".jpg" or ".jpeg" ? "image/jpeg" : ext == ".png" ? "image/png" : "image/webp", SizeBytes = file.Length, UploadedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? "unknown" });
        await db.SaveChangesAsync();
        if (!string.IsNullOrWhiteSpace(oldUrl) && oldUrl.StartsWith("/uploads/inventory/", StringComparison.Ordinal)) { var oldPath = Path.Combine(folder, Path.GetFileName(oldUrl)); if (System.IO.File.Exists(oldPath)) System.IO.File.Delete(oldPath); var oldMetadata = await db.InventoryImages.FirstOrDefaultAsync(x => x.InventoryItemId == item.Id && x.StoragePath == oldUrl); if (oldMetadata is not null) { db.InventoryImages.Remove(oldMetadata); await db.SaveChangesAsync(); } }
        return Ok(new { item.Id, item.ImageUrl });
    }

    [HttpDelete("{id:guid}"), RequirePermission("Inventory.AdjustStock")]
    public async Task<IActionResult> Archive(Guid id)
    {
        var x = await db.InventoryItems.FindAsync(id); if (x is null || x.ArchivedAtUtc is not null) return NotFound();
        var reserved = await db.BookingInventoryReservations.AnyAsync(r => r.InventoryItemId == id && r.ReleasedAtUtc == null);
        if (reserved) return Conflict(new { message = "This item has active booking reservations. Release them before archiving the item." });
        x.IsActive = false; x.ArchivedAtUtc = DateTime.UtcNow; x.UpdatedAtUtc = DateTime.UtcNow; await db.SaveChangesAsync(); return NoContent();
    }

    private bool HasPermission(string permission) => User.IsInRole("Admin") || User.IsInRole("Owner") || User.HasClaim(PermissionCatalog.ClaimType, permission);
    private async Task<bool> CategoryExists(string category) => await db.InventoryCategories.AnyAsync(x => x.IsActive && x.Name == category.Trim());
    private static string? ValidateItem(InventoryItem x)
    {
        if (string.IsNullOrWhiteSpace(x.Name) || x.Name.Trim().Length > 120) return "Item name is required and must be 120 characters or fewer.";
        if (string.IsNullOrWhiteSpace(x.Category) || x.Category.Trim().Length > 80) return "A valid category is required.";
        if (x.QuantityTotal < 0 || x.QuantityDamaged < 0 || x.QuantityDamaged > x.QuantityTotal) return "Quantities must be non-negative and damaged quantity cannot exceed total quantity.";
        if (x.RentalPrice < 0 || x.PurchaseCost < 0 || x.SecurityDeposit < 0 || x.MinimumStockLevel < 0) return "Prices, deposit and minimum stock must be non-negative.";
        if (string.IsNullOrWhiteSpace(x.Unit) || x.Unit.Length > 24) return "A valid stock unit is required.";
        if (string.IsNullOrWhiteSpace(x.Condition) || x.Condition.Length > 80) return "A valid item condition is required.";
        return null;
    }
}
