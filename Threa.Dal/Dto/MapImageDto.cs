using System;

namespace Threa.Dal.Dto;

/// <summary>
/// A stored map image's metadata (a <c>MapImages</c> row without its bytes). The bytes are read and
/// written as streams through <see cref="IMapImageDal"/>.
/// </summary>
public class MapImageDto
{
    public int Id { get; set; }

    /// <summary>SHA-256 of the bytes, lowercase hex: the same image is stored once.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary><c>image/png</c>, <c>image/jpeg</c> or <c>image/webp</c>.</summary>
    public string ContentType { get; set; } = string.Empty;

    /// <summary>Pixels.</summary>
    public int Width { get; set; }

    /// <summary>Pixels.</summary>
    public int Height { get; set; }

    /// <summary>Bytes.</summary>
    public long Length { get; set; }

    /// <summary>The player who first uploaded it.</summary>
    public int UploadedByPlayerId { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Stored only as a character's portrait copy (stage 23), not uploaded: deleted once no portrait row
    /// and no map or scene uses it. An upload of the same bytes by the same player clears it.
    /// </summary>
    public bool PortraitCopy { get; set; }
}
