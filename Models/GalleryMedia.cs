using System.ComponentModel.DataAnnotations;
namespace RajuTentHouse.API.Models;
public sealed class GalleryMedia
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required, MaxLength(160)] public string Title { get; set; } = string.Empty;
    [Required, MaxLength(300)] public string FileName { get; set; } = string.Empty;
    [Required, MaxLength(500)] public string Url { get; set; } = string.Empty;
    [Required, MaxLength(40)] public string ContentType { get; set; } = string.Empty;
    [MaxLength(60)] public string Category { get; set; } = "Events";
    [MaxLength(450)] public string UploadedByUserId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
