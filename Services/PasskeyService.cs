using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;
using PhotoViewer.Storage;
using PhotoViewer.Middleware;

namespace PhotoViewer.Services;

/// <summary>Deployment secret that authorizes a registration or replacement ceremony.</summary>
internal sealed record DeployKeyRequest(string? DeployKey);

/// <summary>WebAuthn browser options and the corresponding single-use server challenge ID.</summary>
internal sealed record PasskeyOptionsResponse(string ChallengeId, JsonElement PublicKey);

/// <summary>Accepts the challenge ID and the JSON serialization of the browser credential.</summary>
internal sealed record PasskeyVerificationRequest(string? ChallengeId, JsonElement Credential);

/// <summary>Indicates whether a single administrator passkey has been registered.</summary>
internal sealed record AdministratorStatusResponse(bool Registered);

internal interface IPasskeyService
{
    Task<AdministratorStatusResponse> StatusAsync(CancellationToken ct);
    Task<PasskeyOptionsResponse> BeginRegistrationAsync(DeployKeyRequest request, bool reset, CancellationToken ct);
    Task<string> FinishRegistrationAsync(PasskeyVerificationRequest request, bool reset, CancellationToken ct);
    Task<PasskeyOptionsResponse> BeginLoginAsync(CancellationToken ct);
    Task<string> FinishLoginAsync(PasskeyVerificationRequest request, CancellationToken ct);
}

internal sealed class PasskeyService(IFido2 fido, AdministratorStore store, ViewerSettings settings) : IPasskeyService
{
    private static readonly byte[] UserId = Encoding.UTF8.GetBytes("PhotoViewer administrator");
    private readonly byte[] deployKeyHash = SHA256.HashData(Encoding.UTF8.GetBytes(settings.DeployKey));

    public async Task<AdministratorStatusResponse> StatusAsync(CancellationToken ct) => new(await store.ReadAsync(ct) is not null);

    public async Task<PasskeyOptionsResponse> BeginRegistrationAsync(DeployKeyRequest request, bool reset, CancellationToken ct)
    {
        if (request.DeployKey is not { Length: > 0 and <= 1024 } key ||
            !CryptographicOperations.FixedTimeEquals(deployKeyHash, SHA256.HashData(Encoding.UTF8.GetBytes(key))))
            throw ApiError.Unauthorized("Incorrect deploy key.");

        var admin = await store.ReadAsync(ct);
        if (reset && admin is null)
            throw ApiError.Conflict("Register the first administrator before resetting a passkey.");
        if (!reset && admin is not null)
            throw ApiError.Conflict("The administrator already exists. Use the reset flow to replace their passkey.");

        var options = fido.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = UserId, Name = "administrator", DisplayName = "PhotoViewer Administrator" },
            AuthenticatorSelection = new AuthenticatorSelection
            {
                ResidentKey = ResidentKeyRequirement.Required,
                UserVerification = UserVerificationRequirement.Required
            },
            AttestationPreference = AttestationConveyancePreference.None
        });

        var json = options.ToJson();
        var challenge = await store.CreateChallengeAsync(reset ? "reset" : "register", admin?.Generation, json, ct);
        return Options(challenge, json);
    }

    public async Task<string> FinishRegistrationAsync(PasskeyVerificationRequest request, bool reset, CancellationToken ct)
    {
        var (id, credential) = Parse<AuthenticatorAttestationRawResponse>(request);
        var challenge = await store.TakeChallengeAsync(id, reset ? "reset" : "register", ct);

        RegisteredPublicKeyCredential registration;
        try
        {
            registration = await fido.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = credential,
                OriginalOptions = CredentialCreateOptions.FromJson(challenge.Options),
                IsCredentialIdUniqueToUserCallback = async (args, token) =>
                {
                    var current = await store.ReadAsync(token);
                    return current is null || !current.CredentialId.AsSpan().SequenceEqual(args.CredentialId);
                }
            }, ct);
        }
        catch (Fido2VerificationException)
        {
            throw ApiError.BadRequest("Passkey registration could not be verified.");
        }

        return await store.SaveAsync(challenge.Generation, registration.Id, registration.PublicKey, registration.SignCount, ct)
            ?? throw ApiError.Conflict("The administrator changed while registration was in progress. Start again.");
    }

    public async Task<PasskeyOptionsResponse> BeginLoginAsync(CancellationToken ct)
    {
        var admin = await store.ReadAsync(ct) ?? throw ApiError.Conflict("The administrator has not been registered.");
        var options = fido.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [new PublicKeyCredentialDescriptor(admin.CredentialId)],
            UserVerification = UserVerificationRequirement.Required
        });

        var json = options.ToJson();
        var challenge = await store.CreateChallengeAsync("login", admin.Generation, json, ct);
        return Options(challenge, json);
    }

    public async Task<string> FinishLoginAsync(PasskeyVerificationRequest request, CancellationToken ct)
    {
        var (id, credential) = Parse<AuthenticatorAssertionRawResponse>(request);
        var challenge = await store.TakeChallengeAsync(id, "login", ct);
        var admin = await store.ReadAsync(ct);
        if (admin is null || admin.Generation != challenge.Generation ||
            credential.RawId is null || !credential.RawId.AsSpan().SequenceEqual(admin.CredentialId))
            throw ApiError.Unauthorized("That credential is not the current administrator passkey.");

        VerifyAssertionResult assertion;
        try
        {
            assertion = await fido.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = credential,
                OriginalOptions = AssertionOptions.FromJson(challenge.Options),
                StoredPublicKey = admin.PublicKey,
                StoredSignatureCounter = admin.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (args, _) => Task.FromResult(
                    UserId.AsSpan().SequenceEqual(args.UserHandle) && admin.CredentialId.AsSpan().SequenceEqual(args.CredentialId))
            }, ct);
        }
        catch (Fido2VerificationException)
        {
            throw ApiError.Unauthorized("Passkey authentication could not be verified.");
        }

        if (!await store.UpdateCounterAsync(admin, assertion.SignCount, ct))
            throw ApiError.Conflict("Another administrator operation completed first. Start again.");
        return admin.Generation;
    }

    private static PasskeyOptionsResponse Options(string challenge, string json)
    {
        using var document = JsonDocument.Parse(json);
        return new PasskeyOptionsResponse(challenge, document.RootElement.Clone());
    }

    private static (string Id, T Credential) Parse<T>(PasskeyVerificationRequest request)
    {
        if (request.ChallengeId is not { Length: 43 } id || request.Credential.ValueKind != JsonValueKind.Object)
            throw ApiError.BadRequest("Send challengeId and the WebAuthn credential object.");
        try
        {
            return (id, request.Credential.Deserialize<T>() ?? throw ApiError.BadRequest("The WebAuthn credential is missing."));
        }
        catch (JsonException)
        {
            throw ApiError.BadRequest("The WebAuthn credential is malformed.");
        }
    }
}
