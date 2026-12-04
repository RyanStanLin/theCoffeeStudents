using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Fido2NetLib;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using PhotoViewer;
using PhotoViewer.Storage;
using PhotoViewer.Endpoints;
using PhotoViewer.Middleware;
using PhotoViewer.Services;

var builder = WebApplication.CreateBuilder(args);
var settings = ViewerSettings.Read(builder);
var origin = settings.Origin.GetLeftPart(UriPartial.Authority);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = ViewerSettings.MaxBatchRequestBytes);
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = ViewerSettings.MaxBatchRequestBytes;
    options.ValueCountLimit = ViewerSettings.MaxBatchPeople + 10;
});
if (settings.TrustedProxy is { } proxy)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(proxy);
    });
}
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.AllowDuplicateProperties = false;
    options.SerializerOptions.PropertyNameCaseInsensitive = false;
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<AdministratorStore>();
builder.Services.AddSingleton<IPhotoProcessor, PhotoProcessor>();
builder.Services.AddScoped<IPeopleService, PeopleService>();
builder.Services.AddScoped<IBatchImporter, BatchImporter>();
builder.Services.AddScoped<BatchUploads>();
builder.Services.AddScoped<IBatchUploads>(services => services.GetRequiredService<BatchUploads>());
builder.Services.AddHostedService<BatchImportWorker>();
builder.Services.AddScoped<IBatchExporter, BatchExporter>();
builder.Services.AddScoped<IAccessService, AccessService>();
builder.Services.AddScoped<IPasskeyService, PasskeyService>();
builder.Services.AddScoped<IAuthorizationHandler, ViewerAuthorizationHandler>();

builder.Services.AddDataProtection().SetApplicationName("PhotoViewer")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(settings.DataDirectory, "key-ring")));
builder.Services.AddFido2(config =>
{
    config.RPID = settings.RelyingPartyId;
    config.RPName = "PhotoViewer";
    config.Origins = new HashSet<string> { origin };
    config.Timeout = 120_000;
    config.ChallengeSize = 32;
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = settings.Origin.Scheme == Uri.UriSchemeHttps ? "__Host-PhotoViewer-Admin" : "PhotoViewer-Admin";
    options.Cookie.HttpOnly = true;
    options.Cookie.Path = "/";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = settings.Origin.Scheme == Uri.UriSchemeHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    options.ExpireTimeSpan = TimeSpan.FromHours(12);
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
    options.Events.OnValidatePrincipal = async context =>
    {
        var generation = context.Principal?.FindFirst(AccessService.AdminGeneration)?.Value;
        var store = context.HttpContext.RequestServices.GetRequiredService<AdministratorStore>();
        if (generation is null || !await store.IsGenerationAsync(generation, context.HttpContext.RequestAborted))
            context.RejectPrincipal();
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AccessService.ViewerPolicy, policy => policy.AddRequirements(new ViewerRequirement()));
    options.AddPolicy(AccessService.AdminPolicy, policy => policy.RequireRole(AccessService.AdminRole));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(AccessEndpoints.CeremonyRateLimit, context => PerClient(context, 30));
    options.AddPolicy(AccessEndpoints.UnlockRateLimit, context => PerClient(context, 8));
    options.OnRejected = (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
            context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    };
});

var app = builder.Build();
await app.Services.GetRequiredService<Database>().InitializeAsync(app.Lifetime.ApplicationStopping);
if (settings.TrustedProxy is not null)
    app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseStaticFiles();
app.UseRouting();
app.Use(async (http, next) =>
{
    if (http.Request.Path.StartsWithSegments("/api"))
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var method = http.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
        {
            if (http.Request.Headers.TryGetValue("Origin", out var requestOrigin) &&
                !string.Equals(requestOrigin.ToString(), origin, StringComparison.OrdinalIgnoreCase))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var bodyLimit = http.GetEndpoint()?.Metadata.GetMetadata<UploadLimit>()?.Bytes ?? 64 * 1024;
            var bodySize = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodySize is { IsReadOnly: false })
                bodySize.MaxRequestBodySize = bodyLimit;
        }
    }

    await next(http);
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();
app.MapGet("/healthz", (CancellationToken _) => TypedResults.Ok(new { status = "ok" }))
    .WithName("Health").WithSummary("Check that the service is running.").WithTags("Health");
app.MapPeople();
app.MapBatchUploads();
app.MapAccess();
app.MapFallbackToFile("/", "index.html");
app.MapFallbackToFile("/admin", "index.html");
await app.RunAsync();

static RateLimitPartition<string> PerClient(HttpContext http, int permits) =>
    RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
