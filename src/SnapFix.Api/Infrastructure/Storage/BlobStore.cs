using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Storage;

/// <summary>The file storage could not do what was asked. Carries no address and no credential.</summary>
public sealed class StorageException(string message, int status, string? errorCode)
    : Exception($"{message} ({status} {errorCode})");

/// <summary>
/// One private container. Storage has no row-level security, so use a name only after a tenant-checked lookup.
/// </summary>
public sealed class BlobStore
{
    private readonly StorageOptions _options;
    private readonly StorageSharedKeyCredential _credential;
    private readonly BlobContainerClient _container;

    public BlobStore(IOptions<StorageOptions> options)
    {
        _options = options.Value;
        _credential = new StorageSharedKeyCredential(_options.AccountName, _options.AccountKey);
        var settings = new BlobClientOptions();
        settings.Retry.MaxRetries = 2;
        settings.Retry.NetworkTimeout = TimeSpan.FromSeconds(20);
        settings.Diagnostics.IsLoggingEnabled = false;
        settings.Diagnostics.IsDistributedTracingEnabled = false;
        _container = new BlobContainerClient(
            new Uri($"{_options.ServiceEndpoint.TrimEnd('/')}/{_options.Container}"), _credential, settings);
    }

    /// <summary>Never overwrites: a name that is taken is an error.</summary>
    public Task UploadAsync(string name, byte[] content, string contentType, CancellationToken cancellationToken) =>
        GuardAsync("The file could not be stored.", () => _container.GetBlobClient(name).UploadAsync(
            BinaryData.FromBytes(content),
            new BlobUploadOptions
            {
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                HttpHeaders = new BlobHttpHeaders { ContentType = contentType, CacheControl = "private, max-age=300" },
            },
            cancellationToken));

    /// <summary>
    /// The blob's content, or null if there is no such blob. A blob longer than <paramref name="maxBytes"/> is an error, and
    /// no more than that is ever held.
    /// </summary>
    public async Task<byte[]?> DownloadAsync(string name, int maxBytes, CancellationToken cancellationToken)
    {
        const string failed = "The file could not be read.";
        try
        {
            var response = await _container.GetBlobClient(name).DownloadStreamingAsync(cancellationToken: cancellationToken);
            using var content = response.Value;
            if (content.Details.ContentLength > maxBytes)
            {
                throw new StorageException(failed, 413, "TooLarge");
            }

            var buffer = new byte[content.Details.ContentLength];
            await content.Content.ReadExactlyAsync(buffer, cancellationToken);
            return buffer;
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
        catch (RequestFailedException exception)
        {
            throw new StorageException(failed, exception.Status, exception.ErrorCode);
        }
        catch (AggregateException exception)
        {
            var last = exception.InnerExceptions.OfType<RequestFailedException>().LastOrDefault();
            throw new StorageException(failed, last?.Status ?? 0, last?.ErrorCode);
        }
    }

    /// <summary>Does nothing if it is already gone.</summary>
    public Task DeleteAsync(string name, CancellationToken cancellationToken) =>
        GuardAsync("The file could not be deleted.", () => _container.GetBlobClient(name).DeleteIfExistsAsync(
            DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken));

    /// <summary>Local development and tests only. Deployed containers are provisioned (Milestone 7).</summary>
    public Task EnsureContainerAsync(CancellationToken cancellationToken) =>
        GuardAsync("The container could not be created.", () =>
            _container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken));

    /// <summary>
    /// A link that lets whoever holds it read this one blob until it expires. Never log it.
    /// </summary>
    public Uri CreateReadLink(string name, DateTimeOffset expiresAt)
    {
        var sas = new BlobSasBuilder(BlobSasPermissions.Read, expiresAt)
        {
            BlobContainerName = _options.Container,
            BlobName = name,
            Resource = "b", // one blob, which the SDK also derives from BlobName
            Protocol = _options.AllowHttpLinks ? SasProtocol.HttpsAndHttp : SasProtocol.Https,
        };
        var path = $"{_options.PublicEndpoint.TrimEnd('/')}/{_options.Container}/{name}";
        return new Uri($"{path}?{sas.ToSasQueryParameters(_credential)}");
    }

    /// <summary>The SDK's exceptions can name addresses and headers, so they are not passed on, even as a cause.</summary>
    private static async Task GuardAsync<T>(string message, Func<Task<T>> action)
    {
        try
        {
            await action();
        }
        catch (RequestFailedException exception)
        {
            throw new StorageException(message, exception.Status, exception.ErrorCode);
        }
        catch (AggregateException exception)
        {
            // Every retry failed.
            var last = exception.InnerExceptions.OfType<RequestFailedException>().LastOrDefault();
            throw new StorageException(message, last?.Status ?? 0, last?.ErrorCode);
        }
    }
}
