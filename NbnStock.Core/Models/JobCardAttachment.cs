namespace NbnStock.Core.Models;

public sealed record JobCardAttachment(string? FileName, byte[] Content, string? MediaType = null)
{
    public static bool IsPdf(string? fileName, string? mediaType) =>
        fileName?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true ||
        (string.IsNullOrWhiteSpace(fileName) &&
         string.Equals(mediaType, "application/pdf", StringComparison.OrdinalIgnoreCase));
}
