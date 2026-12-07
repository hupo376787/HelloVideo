namespace HelloVideo.Models;

public sealed record FileFormatOption(string Extension, string MimeType)
{
    public string Label => Extension.TrimStart('.').ToUpperInvariant();
}
