namespace Tafaqqad.Api.Infrastructure;

/// The optional "location link" of a booking. Only links to well-known map sites are accepted, so a client
/// can't put an arbitrary address in front of an office or an engineer. The server never opens the link.
public static class LocationLinks
{
    public const int MaxLength = 500;

    /// Returns the cleaned link (trimmed), or null when it is not an allowed map link.
    public static string? Normalize(string? url)
    {
        var text = url?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return null;

        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.ToLowerInvariant();
        var allowed = host switch
        {
            "maps.app.goo.gl" => true,
            "goo.gl" => path.StartsWith("/maps"),
            "maps.google.com" => true,
            "google.com" or "www.google.com" => path.StartsWith("/maps"),
            "waze.com" or "www.waze.com" or "ul.waze.com" => true,
            "maps.apple.com" => true,
            "openstreetmap.org" or "www.openstreetmap.org" or "osm.org" => true,
            _ => false
        };
        return allowed ? text : null;
    }
}
