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
            .WithSummary("Queue the uploaded files for import as one batch.")
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(413);
        uploads.MapGet("/{id:guid}/status", Status).WithName("GetBatchUploadStatus")
            .WithSummary("Read the result of an import or check if it is still pending.")
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(413).ProducesProblem(415);
        uploads.MapGet("/pending", Pending).WithName("GetPendingBatchUpload")
            .WithSummary("Find the latest fully uploaded batch available to resume.");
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

    private static async Task<Accepted<BatchUploadStatus>> Complete(Guid id, IBatchUploads uploads, CancellationToken ct)
    {
        await uploads.QueueAsync(id, ct);
        return TypedResults.Accepted($"/api/import/uploads/{id}/status", new BatchUploadStatus(null));
    }

    private static async Task<Ok<BatchUploadStatus>> Status(Guid id, IBatchUploads uploads, CancellationToken ct)
        => TypedResults.Ok(await uploads.GetStatusAsync(id, ct));

    private static async Task<Ok<PendingBatchUpload>> Pending(IBatchUploads uploads, CancellationToken ct)
        => TypedResults.Ok(await uploads.GetPendingAsync(ct));

    private static async Task<NoContent> Cancel(Guid id, IBatchUploads uploads, CancellationToken ct)
    {
        await uploads.CancelAsync(id, ct);
        return TypedResults.NoContent();
    }
}
