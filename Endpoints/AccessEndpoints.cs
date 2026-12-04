using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoViewer.Services;

namespace PhotoViewer.Endpoints;

internal static class AccessEndpoints
{
    internal const string CeremonyRateLimit = "passkey-ceremony";
    internal const string UnlockRateLimit = "visitor-unlock";

    public static void MapAccess(this WebApplication app)
    {
        var access = app.MapGroup("/api/access").WithTags("Access");
        access.MapGet("/status", Status).WithName("ViewerAccessStatus").WithSummary("Check visitor access for this request.");
        access.MapPost("/unlock", Unlock).WithName("UnlockViewer").WithSummary("Exchange the current passcode for a permanent token.")
            .RequireRateLimiting(UnlockRateLimit).ProducesProblem(400).ProducesProblem(401).ProducesProblem(409).ProducesProblem(429);
        access.MapPut("/passcode", SetPasscode).WithName("SetPasscode").WithSummary("Enable or change the visitor passcode.")
            .RequireAuthorization(AccessService.AdminPolicy).ProducesProblem(400).ProducesProblem(401);
        access.MapDelete("/passcode", DisablePasscode).WithName("DisablePasscode").WithSummary("Disable visitor passcode protection.")
            .RequireAuthorization(AccessService.AdminPolicy).ProducesProblem(401);

        var admin = app.MapGroup("/api/admin").WithTags("Administrator");
        admin.MapGet("/status", AdminStatus).WithName("AdministratorStatus").WithSummary("Check whether an administrator passkey exists.");
        admin.MapPost("/logout", Logout).WithName("AdministratorLogout").WithSummary("End the current administrator session.");

        var passkeys = admin.MapGroup("/passkey").RequireRateLimiting(CeremonyRateLimit);
        passkeys.MapPost("/register/options", RegisterOptions).WithName("RegisterPasskeyOptions")
            .WithSummary("Begin the first administrator passkey registration.").ProducesProblem(401).ProducesProblem(409)
            .ProducesProblem(429);
        passkeys.MapPost("/register/verify", RegisterVerify).WithName("RegisterPasskeyVerify")
            .WithSummary("Verify the administrator passkey and sign in.").ProducesProblem(400).ProducesProblem(409)
            .ProducesProblem(429);
        passkeys.MapPost("/reset/options", ResetOptions).WithName("ResetPasskeyOptions")
            .WithSummary("Begin replacing the current administrator passkey.").ProducesProblem(401).ProducesProblem(409)
            .ProducesProblem(429);
        passkeys.MapPost("/reset/verify", ResetVerify).WithName("ResetPasskeyVerify")
            .WithSummary("Install the new passkey and invalidate existing administrator sessions.")
            .ProducesProblem(400).ProducesProblem(409).ProducesProblem(429);
        passkeys.MapPost("/login/options", LoginOptions).WithName("LoginPasskeyOptions")
            .WithSummary("Begin an administrator passkey login.").ProducesProblem(409).ProducesProblem(429);
        passkeys.MapPost("/login/verify", LoginVerify).WithName("LoginPasskeyVerify")
            .WithSummary("Verify the administrator passkey and open a session.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(409).ProducesProblem(429);
    }

    private static async Task<Ok<AccessStatusResponse>> Status(HttpContext http, IAccessService service, CancellationToken ct)
        => TypedResults.Ok(await service.StatusAsync(http, ct));

    private static async Task<Ok<UnlockResponse>> Unlock(PasscodeRequest request, IAccessService service, CancellationToken ct)
        => TypedResults.Ok(await service.UnlockAsync(request, ct));

    private static async Task<NoContent> SetPasscode(PasscodeRequest request, IAccessService service, CancellationToken ct)
    {
        await service.SetPasscodeAsync(request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DisablePasscode(IAccessService service, CancellationToken ct)
    {
        await service.DisablePasscodeAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<AdministratorStatusResponse>> AdminStatus(IPasskeyService service, CancellationToken ct)
        => TypedResults.Ok(await service.StatusAsync(ct));

    private static async Task<Ok<PasskeyOptionsResponse>> RegisterOptions(DeployKeyRequest request, IPasskeyService service,
        CancellationToken ct)
        => TypedResults.Ok(await service.BeginRegistrationAsync(request, false, ct));

    private static async Task<Ok<PasskeyOptionsResponse>> ResetOptions(DeployKeyRequest request, IPasskeyService service,
        CancellationToken ct)
        => TypedResults.Ok(await service.BeginRegistrationAsync(request, true, ct));

    private static async Task<Ok<PasskeyOptionsResponse>> LoginOptions(IPasskeyService service, CancellationToken ct)
        => TypedResults.Ok(await service.BeginLoginAsync(ct));

    private static async Task<NoContent> RegisterVerify(PasskeyVerificationRequest request, HttpContext http, IPasskeyService service,
        CancellationToken ct)
        => await SignInAsync(http, await service.FinishRegistrationAsync(request, false, ct), ct);

    private static async Task<NoContent> ResetVerify(PasskeyVerificationRequest request, HttpContext http, IPasskeyService service,
        CancellationToken ct)
        => await SignInAsync(http, await service.FinishRegistrationAsync(request, true, ct), ct);

    private static async Task<NoContent> LoginVerify(PasskeyVerificationRequest request, HttpContext http, IPasskeyService service,
        CancellationToken ct)
        => await SignInAsync(http, await service.FinishLoginAsync(request, ct), ct);

    private static async Task<NoContent> Logout(HttpContext http, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> SignInAsync(HttpContext http, string generation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "administrator"),
            new Claim(ClaimTypes.Role, AccessService.AdminRole),
            new Claim(AccessService.AdminGeneration, generation)
        ], CookieAuthenticationDefaults.AuthenticationScheme);

        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return TypedResults.NoContent();
    }
}
