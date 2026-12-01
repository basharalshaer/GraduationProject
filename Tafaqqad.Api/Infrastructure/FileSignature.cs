namespace Tafaqqad.Api.Infrastructure;

/// Detects a file's real type from its first bytes ("magic bytes"), never from its name.
public static class FileSignature
{
    private static string? Detect(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47
            && h[4] == 0x0D && h[5] == 0x0A && h[6] == 0x1A && h[7] == 0x0A) return "image/png";
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return "image/jpeg";
        return null;
    }

    /// "image/png", "image/jpeg" or null for an upload.
    public static async Task<string?> DetectImageAsync(IFormFile file)
    {
        var header = new byte[8];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false);
        return Detect(header.AsSpan(0, read));
    }

    /// "image/png", "image/jpeg" or null for a stored file.
    public static string? DetectImage(string fullPath)
    {
        var header = new byte[8];
        using var stream = File.OpenRead(fullPath);
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return Detect(header.AsSpan(0, read));
    }
}