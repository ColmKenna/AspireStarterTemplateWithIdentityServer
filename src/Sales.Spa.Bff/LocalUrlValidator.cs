namespace Sales.Spa.Bff;

internal static class LocalUrlValidator
{
    private static readonly Uri DummyOrigin = new("https://localhost", UriKind.Absolute);

    internal static bool IsSafeLocalUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return false;

        if (url[0] != '/')
            return false;

        if (url.StartsWith("//", StringComparison.Ordinal) ||
            url.StartsWith("/\\", StringComparison.Ordinal))
            return false;

        foreach (char c in url)
            if (c < 0x20 || c == 0x7F)
                return false;

        if (!Uri.TryCreate(url, UriKind.Relative, out Uri? relativeUri))
            return false;

        if (!Uri.TryCreate(DummyOrigin, relativeUri, out Uri? resolvedUri))
            return false;

        return resolvedUri.IsAbsoluteUri &&
            string.Equals(resolvedUri.Scheme, DummyOrigin.Scheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(resolvedUri.Host, DummyOrigin.Host, StringComparison.OrdinalIgnoreCase) &&
            resolvedUri.Port == DummyOrigin.Port;
    }
}
