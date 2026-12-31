using TrueRng.Core.Generators;

namespace TrueRng.Web;

/// <summary>Where the page is served, and the address visitors use to reach it through the reverse proxy.</summary>
public sealed record WebSettings
{
    public const int DefaultPort = 8080;
    public int Port { get; }
    public Uri? PublicUrl { get; }
    /// <summary>The public address's folder, such as "/rng", or empty.</summary>
    public string BasePath { get; } = "";

    public WebSettings(int port, string? publicUrl)
    {
        if (port is < 1 or > 65535) throw new SettingException("The port must be between 1 and 65535.");
        Port = port;
        if (string.IsNullOrWhiteSpace(publicUrl)) return;
        if (!Uri.TryCreate(publicUrl.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http") || url.Host.Length == 0
            || url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || url.AbsolutePath.Contains("//") || url.AbsolutePath.Contains('%'))
            throw new SettingException("The public address must look like https://rng.example.com or https://example.com/rng.");
        PublicUrl = url;
        BasePath = url.AbsolutePath.TrimEnd('/');
    }

    public string LocalUrl => $"http://127.0.0.1:{Port}{BasePath}/";

    /// <summary>
    /// A website can point its own name at 127.0.0.1 and so reach this port from a browser on this PC.
    /// Its requests still carry its own name, so only known names are answered.
    /// </summary>
    public bool KnowsHost(string host) => host.ToLowerInvariant() is "localhost" or "127.0.0.1" or "[::1]"
        || (PublicUrl is not null && host.Equals(PublicUrl.IdnHost, StringComparison.OrdinalIgnoreCase));

    public bool KnowsOrigin(string origin) =>
        new[] { $"http://localhost:{Port}", $"http://127.0.0.1:{Port}", $"http://[::1]:{Port}" }.Contains(origin, StringComparer.OrdinalIgnoreCase)
        || (Port == 80 && new[] { "http://localhost", "http://127.0.0.1", "http://[::1]" }.Contains(origin, StringComparer.OrdinalIgnoreCase))
        || (PublicUrl is not null && origin.Equals($"{PublicUrl.Scheme}://{PublicUrl.IdnHost}{(PublicUrl.IsDefaultPort ? "" : $":{PublicUrl.Port}")}", StringComparison.OrdinalIgnoreCase));
}
