using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using PhotoViewer.Middleware;
using PhotoViewer.Services;

namespace PhotoViewer.Endpoints;

internal sealed record UploadLimit(long Bytes);

internal static class PeopleEndpoints
{
    private static readonly UploadLimit SinglePhotoLimit = new(ViewerSettings.MaxPhotoBytes + 64 * 1024);
    private static readonly UploadLimit BatchLimit = new(ViewerSettings.MaxBatchRequestBytes);

    public static void MapPeople(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("People");
        var read = api.MapGroup("").RequireAuthorization(AccessService.ViewerPolicy);
        var write = api.MapGroup("/people").RequireAuthorization(AccessService.AdminPolicy);

        read.MapGet("/people", List).WithName("ListPeople")
            .WithSummary("List people, optionally by name or pinyin.").ProducesProblem(400).ProducesProblem(401);
        read.MapGet("/predict", Predict).WithName("PredictName")
            .WithSummary("Return ranked person matches and the text to append.").ProducesProblem(400).ProducesProblem(401);
        read.MapGet("/people/{id:long}", Get).WithName("GetPerson")
            .WithSummary("Get one person by ID.").ProducesProblem(404).ProducesProblem(401);
        read.MapGet("/people/{id:long}/photo", GetOriginal).WithName("GetPhoto")
            .WithSummary("Get the original photo.").Produces(200, contentType: "image/jpeg",
                additionalContentTypes: ["image/png", "image/webp"]).Produces(304).ProducesProblem(404).ProducesProblem(401);
        read.MapMethods("/people/{id:long}/photo", ["HEAD"], GetOriginal).WithName("HeadPhoto")
            .WithSummary("Get headers for the original photo.").Produces(304).ProducesProblem(404).ProducesProblem(401);
        read.MapGet("/people/{id:long}/photo/preview", GetPreview).WithName("GetPreview")
            .WithSummary("Get the precomputed WebP preview.").Produces(200, contentType: "image/webp")
            .Produces(304).ProducesProblem(404).ProducesProblem(401);
        read.MapMethods("/people/{id:long}/photo/preview", ["HEAD"], GetPreview).WithName("HeadPreview")
            .WithSummary("Get headers for the WebP preview.").Produces(304).ProducesProblem(404).ProducesProblem(401);

        write.MapPost("", Create).WithName("CreatePerson").WithSummary("Create one person with their photo.")
            .WithMetadata(SinglePhotoLimit).Accepts<CreateForm>("multipart/form-data").ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(413).ProducesProblem(415);
        write.MapPut("/{id:long}", Update).WithName("UpdatePerson").WithSummary("Replace a person's details.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(404);
        write.MapPut("/{id:long}/photo", ReplacePhoto).WithName("ReplacePhoto")
            .WithSummary("Replace a person's photo and regenerate the preview and color.")
            .WithMetadata(SinglePhotoLimit).Accepts<PhotoForm>("multipart/form-data").ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(404).ProducesProblem(413).ProducesProblem(415);
        write.MapDelete("/{id:long}", Delete).WithName("DeletePerson").WithSummary("Delete a person and their photo.")
            .ProducesProblem(401).ProducesProblem(404);

        var imports = app.MapGroup("/api/import").WithTags("Imports").RequireAuthorization(AccessService.AdminPolicy);
        imports.MapPost("/zip", ImportZip).WithName("ImportZip").WithSummary("Import a ZIP containing batch.json and img/.")
            .WithMetadata(BatchLimit).Accepts<ZipForm>("multipart/form-data").ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(413).ProducesProblem(415);
        imports.MapPost("/folder", ImportFolder).WithName("ImportFolder").WithSummary("Import a folder as multipart files.")
            .WithMetadata(BatchLimit).Accepts<FolderForm>("multipart/form-data")
            .WithDescription("Name each file part batch.json or its exact path under img/.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(413).ProducesProblem(415);

        app.MapGet("/api/export/zip", ExportZip).WithTags("Exports").WithName("ExportZip")
            .WithSummary("Download people and their original photos in import format.")
            .WithDescription("A single batch has batch.json and img/ at the ZIP root. Larger exports group importable batches in separate folders.")
            .RequireAuthorization(AccessService.AdminPolicy).Produces<Stream>(200, "application/zip").ProducesProblem(401);
    }

    private static async Task<Ok<PeopleResponse>> List(string? q, int? limit, int? offset, IPeopleService service, CancellationToken ct)
        => TypedResults.Ok(await service.ListAsync(q, limit, offset, ct));

    private static async Task<Ok<PredictionResponse>> Predict(string? q, int? limit, IPeopleService service, CancellationToken ct)
        => TypedResults.Ok(await service.PredictAsync(q, limit, ct));

    private static async Task<Ok<PersonResponse>> Get(long id, IPeopleService service, CancellationToken ct)
        => TypedResults.Ok(await service.GetAsync(id, ct) ?? throw MissingPerson());

    private static Task<FileContentHttpResult> GetOriginal(long id, HttpContext http, IPeopleService service, CancellationToken ct)
        => GetPhoto(id, false, http, service, ct);

    private static Task<FileContentHttpResult> GetPreview(long id, HttpContext http, IPeopleService service, CancellationToken ct)
        => GetPhoto(id, true, http, service, ct);

    private static async Task<FileContentHttpResult> GetPhoto(long id, bool preview, HttpContext http, IPeopleService service,
        CancellationToken ct)
    {
        var file = await service.GetPhotoAsync(id, preview, ct) ?? throw MissingPerson();
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.Vary = "Authorization, Cookie";
        var representation = preview ? "preview" : "original";
        return TypedResults.File(file.Bytes, file.ContentType, entityTag: new EntityTagHeaderValue($"\"{file.Version}-{representation}\""));
    }

    private static async Task<Created<PersonResponse>> Create(HttpRequest request, IPeopleService service, CancellationToken ct)
    {
        var form = await ReadFormAsync(request, ct);
        if (!DateOnly.TryParseExact(form["birthDate"], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var birthDate))
            throw ApiError.BadRequest("birthDate must be formatted as YYYY-MM-DD.");

        var fields = new PersonRequest(form["name"], form["englishName"], form["gender"], form["grade"], birthDate);
        var person = await service.CreateAsync(fields, SingleFile(form, "photo"), ct);
        return TypedResults.Created($"/api/people/{person.Id}", person);
    }

    private static async Task<Ok<PersonResponse>> Update(long id, PersonRequest request, IPeopleService service, CancellationToken ct)
        => TypedResults.Ok(await service.UpdateAsync(id, request, ct) ?? throw MissingPerson());

    private static async Task<Ok<PersonResponse>> ReplacePhoto(long id, HttpRequest request, IPeopleService service, CancellationToken ct)
    {
        var form = await ReadFormAsync(request, ct);
        return TypedResults.Ok(await service.ReplacePhotoAsync(id, SingleFile(form, "photo"), ct) ?? throw MissingPerson());
    }

    private static async Task<NoContent> Delete(long id, IPeopleService service, CancellationToken ct)
    {
        if (!await service.DeleteAsync(id, ct))
            throw MissingPerson();
        return TypedResults.NoContent();
    }

    private static async Task<Created<BatchResponse>> ImportZip(HttpRequest request, IBatchImporter importer, CancellationToken ct)
    {
        var form = await ReadFormAsync(request, ct);
        var result = await importer.ImportZipAsync(SingleFile(form, "archive"), ct);
        return TypedResults.Created($"/api/people/{result.PersonIds[0]}", result);
    }

    private static async Task<Created<BatchResponse>> ImportFolder(HttpRequest request, IBatchImporter importer, CancellationToken ct)
    {
        var form = await ReadFormAsync(request, ct);
        var result = await importer.ImportFolderAsync(form.Files, ct);
        return TypedResults.Created($"/api/people/{result.PersonIds[0]}", result);
    }

    private static PushStreamHttpResult ExportZip(HttpContext http, IBatchExporter exporter, CancellationToken ct)
    {
        // .NET 10 writes each ZIP entry's data descriptor synchronously when closing it.
        if (http.Features.Get<IHttpBodyControlFeature>() is { } bodyControl)
            bodyControl.AllowSynchronousIO = true;

        return TypedResults.Stream(output => exporter.WriteZipAsync(output, ct), "application/zip", "photoviewer-batch.zip");
    }

    private static async Task<IFormCollection> ReadFormAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType || !request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            throw ApiError.Unsupported("Send multipart/form-data.");
        try
        {
            return await request.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            throw ApiError.BadRequest("The multipart request could not be read or exceeded a form limit.");
        }
    }

    private static IFormFile SingleFile(IFormCollection form, string field)
    {
        if (form.Files.Count != 1 || form.Files[0].Name != field)
            throw ApiError.BadRequest($"Upload exactly one file in the {field} part.");
        return form.Files[0];
    }

    private static ApiError MissingPerson() => new(StatusCodes.Status404NotFound, "Person not found.");

    /// <summary>Person fields and one photo file for multipart creation.</summary>
    internal sealed record CreateForm(string Name, string? EnglishName, string Gender, string Grade, DateOnly BirthDate, IFormFile Photo);

    /// <summary>One photo file.</summary>
    internal sealed record PhotoForm(IFormFile Photo);

    /// <summary>The ZIP upload.</summary>
    internal sealed record ZipForm(IFormFile Archive);

    /// <summary>Folder files. Each multipart file field is named by its relative path.</summary>
    internal sealed record FolderForm([property: JsonPropertyName("batch.json")] IFormFile BatchJson);
}
