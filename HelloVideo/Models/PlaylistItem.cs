namespace HelloVideo.Models;

public sealed record PlaylistItem(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
}
