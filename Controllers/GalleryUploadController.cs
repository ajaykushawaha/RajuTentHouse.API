using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Route("api/gallery"), Authorize]
public sealed class GalleryUploadController(IWebHostEnvironment environment, AppDbContext db) : ControllerBase
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private static readonly string[] Categories = ["Weddings", "Receptions", "Birthdays", "Corporate", "Decorations", "Equipment", "Other"];

    [HttpGet, RequirePermission("Gallery.Manage")]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await db.GalleryMedia.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).Select(x => new { x.Id, x.Title, x.FileName, x.Url, x.ContentType, x.Category, x.CreatedAtUtc }).ToListAsync(ct));

    [HttpPost("upload"), RequirePermission("Gallery.Manage"), RequestSizeLimit(MaxBytes + 64 * 1024)]
    public async Task<IActionResult> Upload(IFormFile file, [FromForm] string? title, [FromForm] string? category, CancellationToken ct)
    {
        if (file is null || file.Length <= 0) return BadRequest(new { message = "Choose an image file." });
        if (file.Length > MaxBytes) return BadRequest(new { message = "Images must be 5 MB or smaller." });
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp")) return BadRequest(new { message = "Only JPG, JPEG, PNG and WebP images are accepted." });
        await using var input = file.OpenReadStream();
        var header = new byte[12]; var read = await input.ReadAsync(header.AsMemory(0, header.Length), ct);
        var type = DetectImageType(header, read);
        if (type is null) return BadRequest(new { message = "The uploaded file content is not a supported image." });
        var expectedExt = type == "image/jpeg" ? new[] { ".jpg", ".jpeg" } : type == "image/png" ? new[] { ".png" } : new[] { ".webp" };
        if (!expectedExt.Contains(extension)) return BadRequest(new { message = "The file extension does not match its image content." });
        if (!string.IsNullOrWhiteSpace(category) && !Categories.Contains(category, StringComparer.OrdinalIgnoreCase)) return BadRequest(new { message = "Select a supported gallery category." });
        var folder = Path.Combine(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), "uploads", "gallery");
        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():N}{extension}"; var destination = Path.Combine(folder, name);
        input.Position = 0; await using (var output = System.IO.File.Create(destination)) await input.CopyToAsync(output, ct);
        var media = new GalleryMedia { Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(file.FileName)[..Math.Min(Path.GetFileNameWithoutExtension(file.FileName).Length, 160)] : title.Trim()[..Math.Min(title.Trim().Length, 160)], FileName = name, Url = $"/uploads/gallery/{name}", ContentType = type, Category = string.IsNullOrWhiteSpace(category) ? "Other" : Categories.First(c => c.Equals(category, StringComparison.OrdinalIgnoreCase)), UploadedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty, CreatedAtUtc = DateTime.UtcNow };
        db.GalleryMedia.Add(media);
        db.SecurityEvents.Add(new SecurityEvent { UserId = media.UploadedByUserId, EventType = "gallery.image_uploaded", Succeeded = true, Details = $"media={media.Id}; category={media.Category}; bytes={file.Length}", IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers.UserAgent.ToString(), CreatedAtUtc = DateTime.UtcNow });
        try { await db.SaveChangesAsync(ct); }
        catch { System.IO.File.Delete(destination); throw; }
        return Created($"/api/gallery/{media.Id}", new { media.Id, media.Title, media.FileName, media.Url, media.ContentType, media.Category, media.CreatedAtUtc });
    }

    [HttpDelete("{id:guid}"), RequirePermission("Gallery.Manage")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var media = await db.GalleryMedia.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (media is null) return NotFound(new { message = "Gallery image not found." });
        var safeName = Path.GetFileName(media.FileName);
        var folder = Path.Combine(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), "uploads", "gallery");
        var path = Path.Combine(folder, safeName);
        db.GalleryMedia.Remove(media);
        db.SecurityEvents.Add(new SecurityEvent { UserId = User.FindFirstValue(ClaimTypes.NameIdentifier), EventType = "gallery.image_deleted", Succeeded = true, Details = $"media={id}", IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(), UserAgent = Request.Headers.UserAgent.ToString(), CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        return NoContent();
    }

    private static string? DetectImageType(byte[] b, int n)
    {
        if (n >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (n >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        if (n >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return "image/webp";
        return null;
    }
}
