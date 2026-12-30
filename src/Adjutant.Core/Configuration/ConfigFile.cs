namespace Adjutant.Core.Configuration;

/// <summary>
/// Writes appsettings.json. Everything that changes the file goes through here, because it holds
/// all accounts, provider records and console settings: a writer that saves an old copy, or half
/// of a new one, loses settings that it never meant to touch.
/// </summary>
public static class ConfigFile
{
    /// <summary>
    /// Held from the read to the write of a change, by every service in this process that changes
    /// the file. It does not cover another process, so the CLI reads the file right before it writes.
    /// </summary>
    public static SemaphoreSlim Lock { get; } = new(1, 1);

    /// <summary>
    /// Replaces the file in one step: a reader sees the old or the new content, and a crash or a
    /// full disk leaves the old file.
    /// </summary>
    public static async Task WriteAsync(string path, string json, CancellationToken ct = default)
    {
        // Follow a symbolic link, so that its target is replaced and not the link.
        path = Path.GetFullPath(path);
        var exists = File.Exists(path);
        if (exists)
            path = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // The CLI and the server can write at the same time, so the name is unique.
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            // The new file keeps the access rights of the old one.
            if (exists && !OperatingSystem.IsWindows())
                options.UnixCreateMode = File.GetUnixFileMode(path);

            await using (var stream = new FileStream(temp, options))
            {
                await using (var writer = new StreamWriter(stream, leaveOpen: true))
                    await writer.WriteAsync(json.AsMemory(), ct);
                stream.Flush(flushToDisk: true);
            }

            // The umask can have removed some of the rights.
            if (options.UnixCreateMode is { } mode && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, mode);

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
