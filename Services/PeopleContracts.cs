using System.Text;
using System.Text.Json;
using PhotoViewer.Middleware;

namespace PhotoViewer.Services;

/// <summary>Person fields used for creation and replacement. Birth date is a calendar date.</summary>
internal sealed record PersonRequest(string? Name, string? EnglishName, string? Gender, string? Grade, DateOnly? BirthDate);

/// <summary>Person and the URLs of their original photo and thumbnail.</summary>
internal sealed record PersonResponse(long Id, string Name, string? EnglishName, string Gender, string Grade,
    DateOnly BirthDate, PhotoResponse Photo);

/// <summary>Photo URLs, thumbnail dimensions, and a CSS hex color.</summary>
internal sealed record PhotoResponse(string Url, string PreviewUrl, int PreviewWidth, int PreviewHeight, string DominantColor);

/// <summary>A page of people. Use nextOffset with the same query to fetch the next page.</summary>
internal sealed record PeopleResponse(IReadOnlyList<PersonResponse> People, int? NextOffset);

/// <summary>A person and the value and field matched by the prediction.</summary>
internal sealed record PredictionMatch(PersonResponse Person, string MatchedField, string MatchedValue, int MatchStart, int MatchLength);

/// <summary>Ordered matches and the characters to append for the first match, when it is a prefix.</summary>
internal sealed record PredictionResponse(string Query, string? Completion, IReadOnlyList<PredictionMatch> Matches);

internal static class BatchFormat
{
    public const string ManifestName = "batch.json";
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false
    };
}

/// <summary>Batch manifest containing one entry per person.</summary>
internal sealed record BatchRequest(IReadOnlyList<BatchPersonRequest?>? People);

/// <summary>Person fields and the photo path relative to batch.json.</summary>
internal sealed record BatchPersonRequest(string? Name, string? EnglishName, string? Gender, string? Grade,
    DateOnly? BirthDate, string? PhotoPath)
{
    public PersonRequest ToPerson() => new(Name, EnglishName, Gender, Grade, BirthDate);
}

/// <summary>IDs of the records created by a successful batch.</summary>
internal sealed record BatchResponse(int Count, IReadOnlyList<long> PersonIds);

internal sealed record PersonData(string Name, string? EnglishName, string Gender, string Grade, DateOnly BirthDate)
{
    public static PersonData Validate(PersonRequest request)
    {
        return new PersonData(
            Field(request.Name, "name", 120),
            string.IsNullOrWhiteSpace(request.EnglishName) ? null : Field(request.EnglishName, "englishName", 120),
            Field(request.Gender, "gender", 40),
            Field(request.Grade, "grade", 40),
            request.BirthDate ?? throw ApiError.BadRequest("birthDate is required and must be formatted as YYYY-MM-DD."));
    }

    public static string SearchQuery(string? query)
    {
        var value = query?.Trim() ?? "";
        return value.Length == 0 ? "" : Field(value, "q", 120);
    }

    private static string Field(string? input, string name, int maxLength)
    {
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || value.Any(char.IsControl))
            throw ApiError.BadRequest($"{name} must contain 1 to {maxLength} characters without control characters.");
        return value.Normalize(NormalizationForm.FormC);
    }
}
