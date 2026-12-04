using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using PhotoViewer.Storage;
using PhotoViewer.Middleware;

namespace PhotoViewer.Services;

/// <summary>A visitor passcode.</summary>
internal sealed record PasscodeRequest(string? Passcode);

/// <summary>A bearer token that stays valid while the current visitor passcode remains active.</summary>
internal sealed record UnlockResponse(string Token);

/// <summary>The visitor access mode and access state for the current request.</summary>
internal sealed record AccessStatusResponse(bool PasscodeEnabled, bool CanView, bool IsAdministrator);

internal interface IAccessService
{
    Task<AccessStatusResponse> StatusAsync(HttpContext http, CancellationToken ct);
    Task<UnlockResponse> UnlockAsync(PasscodeRequest request, CancellationToken ct);
    Task SetPasscodeAsync(PasscodeRequest request, CancellationToken ct);
    Task DisablePasscodeAsync(CancellationToken ct);
}

internal sealed class AccessService(Database database, IDataProtectionProvider protection) : IAccessService
{
    public const string ViewerPolicy = "viewer";
    public const string AdminPolicy = "administrator";
    public const string AdminRole = "administrator";
    public const string AdminGeneration = "viewer_admin_generation";

    private static readonly PasswordHasher<string> Hasher = new(new Microsoft.Extensions.Options.OptionsWrapper<PasswordHasherOptions>(
        new PasswordHasherOptions { IterationCount = 210_000 }));

    private readonly IDataProtector tokens = protection.CreateProtector("PhotoViewer.VisitorAccess.v1");

    public async Task<AccessStatusResponse> StatusAsync(HttpContext http, CancellationToken ct)
    {
        var (hash, version) = await ReadSettingsAsync(ct);
        var admin = http.User.IsInRole(AdminRole);
        return new AccessStatusResponse(hash is not null, admin || hash is null || IsValidToken(http, version), admin);
    }

    public async Task<UnlockResponse> UnlockAsync(PasscodeRequest request, CancellationToken ct)
    {
        var passcode = Validate(request);
        var (hash, version) = await ReadSettingsAsync(ct);
        if (hash is null)
            throw ApiError.Conflict("Visitor passcode is disabled.");
        if (Hasher.VerifyHashedPassword("visitor", hash, passcode) == PasswordVerificationResult.Failed)
            throw ApiError.Unauthorized("Incorrect passcode.");

        return new UnlockResponse(tokens.Protect(version));
    }

    public Task SetPasscodeAsync(PasscodeRequest request, CancellationToken ct)
    {
        var passcode = Validate(request);
        return SaveSettingsAsync(Hasher.HashPassword("visitor", passcode), ct);
    }

    public Task DisablePasscodeAsync(CancellationToken ct) => SaveSettingsAsync(null, ct);

    private bool IsValidToken(HttpContext http, string version)
    {
        if (!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization, out var auth) ||
            !auth.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            auth.Parameter is not { Length: > 0 and <= 1024 } token)
            return false;
        try
        {
            return string.Equals(tokens.Unprotect(token), version, StringComparison.Ordinal);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private async Task<(string? Hash, string Version)> ReadSettingsAsync(CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var command = Database.Command(connection, "SELECT passcode_hash, version FROM access_settings WHERE id = 1;");
        using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException("Missing access settings.");
        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetString(1));
    }

    private async Task SaveSettingsAsync(string? hash, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var command = Database.Command(connection, "UPDATE access_settings SET passcode_hash = $hash, version = $version WHERE id = 1;");
        command.Parameters.AddWithValue("$hash", (object?)hash ?? DBNull.Value);
        command.Parameters.AddWithValue("$version", Guid.NewGuid().ToString("N"));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string Validate(PasscodeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Passcode) || request.Passcode.Length > 128)
            throw ApiError.BadRequest("Passcode must be nonblank and no longer than 128 characters.");
        return request.Passcode;
    }
}

internal sealed class ViewerRequirement : IAuthorizationRequirement;

internal sealed class ViewerAuthorizationHandler(IAccessService access) : AuthorizationHandler<ViewerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ViewerRequirement requirement)
    {
        if (context.Resource is HttpContext http && (await access.StatusAsync(http, http.RequestAborted)).CanView)
            context.Succeed(requirement);
    }
}
