using System.Net;

namespace PhotoViewer;

internal sealed record ViewerSettings(string DataDirectory, Uri Origin, string RelyingPartyId, string DeployKey, IPAddress? TrustedProxy)
{
    public const int MaxPhotoBytes = 20 * 1024 * 1024;
    public const int MaxBatchMiB = 512;
    public const int MaxBatchBytes = MaxBatchMiB * 1024 * 1024;
    public const int MaxBatchRequestBytes = MaxBatchBytes + 2 * 1024 * 1024;
    public const int MaxManifestBytes = 2 * 1024 * 1024;
    public const int MaxBatchPeople = 2_000;
    public const int PreviewSize = 128;

    public static ViewerSettings Read(WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection("PhotoViewer");
        var deployKey = section["DeployKey"];
        if (string.IsNullOrWhiteSpace(deployKey) || deployKey.Length > 1024)
            throw new InvalidOperationException("Set PhotoViewer__DeployKey to a nonempty deployment secret (max 1024 characters).");

        var originText = section["Origin"] ?? (builder.Environment.IsDevelopment() ? "http://localhost:5080" : null);
        if (!Uri.TryCreate(originText, UriKind.Absolute, out var origin) ||
            (origin.Scheme != Uri.UriSchemeHttps &&
             !(builder.Environment.IsDevelopment() && origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttp)) ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0)
        {
            throw new InvalidOperationException("Set PhotoViewer__Origin to the application's HTTPS origin, without a path. Development allows HTTP loopback.");
        }

        var relyingPartyId = section["RelyingPartyId"] ?? origin.IdnHost;
        if (!origin.IdnHost.Equals(relyingPartyId, StringComparison.OrdinalIgnoreCase) &&
            !origin.IdnHost.EndsWith("." + relyingPartyId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("PhotoViewer__RelyingPartyId must be the origin host or its parent domain.");

        IPAddress? trustedProxy = null;
        if (section["TrustedProxy"] is { } proxy && !IPAddress.TryParse(proxy, out trustedProxy))
            throw new InvalidOperationException("PhotoViewer__TrustedProxy must be the IP address of the reverse proxy.");

        var dataDirectory = Path.GetFullPath(section["DataDirectory"] ?? "data", builder.Environment.ContentRootPath);
        return new ViewerSettings(dataDirectory, origin, relyingPartyId.ToLowerInvariant(), deployKey, trustedProxy);
    }
}
