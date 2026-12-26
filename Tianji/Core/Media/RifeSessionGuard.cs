namespace Tianji.Core.Media;

/// <summary>Leave a marker only when a process exits without releasing its native display session.</summary>
internal sealed class RifeSessionGuard : IDisposable
{
    private readonly FileStream _lease;

    public RifeSessionGuard(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".active");
        _lease = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Delete);
    }

    public static bool ConsumeInterruptedSession(string directory)
    {
        bool found = false;
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.active"))
            {
                try
                {
                    // Exclusive access fails while another running instance holds its marker.
                    using var stale = new FileStream(path, FileMode.Open, FileAccess.ReadWrite,
                        FileShare.None, 1, FileOptions.DeleteOnClose);
                    found = true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return found;
    }

    public void Dispose()
    {
        try { File.Delete(_lease.Name); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { _lease.Dispose(); }
    }
}
