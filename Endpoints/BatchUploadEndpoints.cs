using Microsoft.AspNetCore.Http.HttpResults;
using PhotoViewer.Services;

namespace PhotoViewer.Endpoints;

internal static class BatchUploadEndpoints
{
    public static void MapBatchUploads(this WebApplication app)
    {
        var uploads = app.MapGroup("/api/import/uploads").WithTags("Imports").RequireAuthorization(AccessService.AdminPolicy);
        uploads.MapPost("", Create).WithName("CreateBatchUpload")
            .WithSummary("Stage a ZIP or folder import for chunked upload.")
            .WithMetadata(new UploadLimit(BatchUploads.ChunkBytes))
            .ProducesProblem(400).ProducesProblem(409).ProducesProblem(413);
        uploads.MapPut("/{id:guid}/chunks/{index:int}", WriteChunk).WithName("WriteBatchUploadChunk")
            .WithSummary("Send the next 8 MiB chunk, or the remaining bytes of the last chunk.")
            .WithMetadata(new UploadLimit(BatchUploads.ChunkBytes))
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(413);
        uploads.MapPost("/{id:guid}/complete", Complete).WithName("CompleteBatchUpload")
            .WithSummary("Validate and import the uploaded files as one batch.")
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(413);
        uploads.MapDelete("/{id:guid}", Cancel).WithName("CancelBatchUpload")
            .WithSummary("Discard staged files for an unfinished import.");
    }

    private static async Task<Created<BatchUploadResponse>> Create(CreateBatchUploadRequest request, IBatchUploads uploads, CancellationToken ct)
    {
        var upload = await uploads.CreateAsync(request, ct);
        return TypedResults.Created($"/api/import/uploads/{upload.Id}", upload);
    }

    private static async Task<NoContent> WriteChunk(Guid id, int index, HttpRequest request, IBatchUploads uploads, CancellationToken ct)
    {
        await uploads.WriteChunkAsync(id, index, request, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Created<BatchResponse>> Complete(Guid id, IBatchUploads uploads, CancellationToken ct)
    {
        var result = await uploads.CompleteAsync(id, ct);
        return TypedResults.Created($"/api/people/{result.PersonIds[0]}", result);
    }

    private static async Task<NoContent> Cancel(Guid id, IBatchUploads uploads, CancellationToken ct)
    {
        await uploads.CancelAsync(id, ct);
        return TypedResults.NoContent();
    }
}
