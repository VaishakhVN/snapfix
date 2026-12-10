using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Storage;

/// <summary>A storage failure. It never names a path: a path holds a shop's and a photo's IDs.</summary>
public sealed class StorageException(string message) : Exception(message);

/// <summary>
/// Photos as files in one folder on the shop's computer (ADR 0022): a Docker volume that only the API mounts, besides the
/// backup tool. The folder has no row-level security, so a file is named only after an RLS-protected lookup of its
/// <c>message_photos</c> row, and only from the shop's and the photo's IDs: no name from a request reaches a path. A file is
/// written once, never overwritten, and deleted only by its cleanup job.
/// </summary>
public sealed class PhotoStore
{
    /// <summary>
    /// Written into an empty folder at the first start. The backup tool requires it, so a wrong mount is refused, and the API
    /// refuses a folder that holds files without it.
    /// </summary>
    public const string MarkerName = ".snapfix-photo-store";

    public const string MarkerContent = "snapfix-photos 1\n";

    private const string TemporarySuffix = ".partial";

    private readonly string _root;

    public PhotoStore(IOptions<PhotoStoreOptions> options)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Value.Root));
    }

    /// <summary>
    /// At startup: creates the folder if it is missing, marks an empty one as the store, and refuses one that holds other
    /// files. Then checks that a file can be written and removed, so that a store this process cannot write fails at start,
    /// not at the first photo. Removes files left by writes that were interrupted long ago.
    /// </summary>
    public void Prepare(TimeProvider time)
    {
        var marker = Path.Combine(_root, MarkerName);
        try
        {
            CreateDirectory(_root);
            if (!File.Exists(marker))
            {
                if (Directory.EnumerateFileSystemEntries(_root).Any())
                {
                    throw new StorageException("The photo folder holds files but is not a SnapFix photo store.");
                }

                WriteNew(marker, System.Text.Encoding.ASCII.GetBytes(MarkerContent));
            }
            else if (File.ReadAllText(marker) != MarkerContent)
            {
                throw new StorageException("The photo folder is a photo store of another format.");
            }

            var probe = Path.Combine(_root, $".probe-{Guid.NewGuid():N}{TemporarySuffix}");
            WriteNew(probe, [1]);
            File.Delete(probe);

            var stale = time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1);
            foreach (var file in Directory.EnumerateFiles(_root, "*" + TemporarySuffix, SearchOption.AllDirectories))
            {
                if (File.GetLastWriteTimeUtc(file) < stale)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StorageException("The photo folder cannot be used: it must exist and be writable by SnapFix.");
        }
    }

    /// <summary>
    /// Never overwrites: a photo that exists already is an error. Written to a temporary file in the same folder, flushed to
    /// disk, then given its name in one step, so that a reader sees the whole photo or none.
    /// </summary>
    public Task UploadAsync(Guid tenantId, Guid photoId, byte[] content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = PathOf(tenantId, photoId);
        var temporary = $"{path}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}{TemporarySuffix}";
        try
        {
            CreateDirectory(Path.GetDirectoryName(path)!);
            WriteNew(temporary, content);
            File.Move(temporary, path, overwrite: false); // fails if the name is taken
            return Task.CompletedTask;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            throw new StorageException("The photo could not be stored.");
        }
    }

    /// <summary>
    /// The photo's bytes, or null if there is no such file (a photo that never arrived, or one from before this store). A
    /// file longer than <paramref name="maxBytes"/> is an error, and no more than that is ever read.
    /// </summary>
    public async Task<byte[]?> DownloadAsync(Guid tenantId, Guid photoId, int maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = new FileStream(
                PathOf(tenantId, photoId), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous);
            if (file.Length > maxBytes)
            {
                throw new StorageException("The photo is larger than allowed.");
            }

            var buffer = new byte[file.Length];
            await file.ReadExactlyAsync(buffer, cancellationToken);
            return buffer;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StorageException("The photo could not be read.");
        }
    }

    /// <summary>Does nothing if it is already gone.</summary>
    public Task DeleteAsync(Guid tenantId, Guid photoId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Delete(PathOf(tenantId, photoId));
            return Task.CompletedTask;
        }
        catch (DirectoryNotFoundException)
        {
            return Task.CompletedTask;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StorageException("The photo could not be deleted.");
        }
    }

    /// <summary>
    /// The shop's folder and the photo's file, named only from the two IDs. Containment is checked as well, so that a
    /// change here can never reach outside the store.
    /// </summary>
    internal string PathOf(Guid tenantId, Guid photoId)
    {
        if (tenantId == Guid.Empty || photoId == Guid.Empty)
        {
            throw new ArgumentException("A photo needs its shop's and its own ID.");
        }

        var path = Path.GetFullPath(Path.Combine(_root, tenantId.ToString("D"), photoId.ToString("D")));
        return path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new InvalidOperationException("A photo's path left the photo store.");
    }

    private static void CreateDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            Directory.CreateDirectory(path);
        }
    }

    /// <summary>A new file only, readable and writable by its owner alone, flushed to the disk before it is closed.</summary>
    private static void WriteNew(string path, byte[] content)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.WriteThrough,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var file = new FileStream(path, options);
        file.Write(content);
        file.Flush(flushToDisk: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left for the clean-up at the next start.
        }
    }
}
