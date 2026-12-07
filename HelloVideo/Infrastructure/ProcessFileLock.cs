namespace HelloVideo.Infrastructure;

internal static class ProcessFileLock
{
    public static async Task<FileStream> AcquireAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var deadline = Environment.TickCount64 + 5000;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (Environment.TickCount64 < deadline) { await Task.Delay(25).ConfigureAwait(false); }
        }
    }
}
