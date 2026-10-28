using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;

namespace Catalog.Api.Images;

public sealed class MinioOptions
{
    public string Endpoint { get; set; } = "localhost:9000";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string Bucket { get; set; } = "product-images";
}

/// <summary>Product images in MinIO (S3 API). The bucket is private; images are served through Catalog.</summary>
public sealed class ImageStorage(IMinioClient minio, IOptions<MinioOptions> options, ILogger<ImageStorage> logger)
{
    private readonly string _bucket = options.Value.Bucket;

    public async Task UploadAsync(string objectKey, Stream content, long size, string contentType, CancellationToken ct)
    {
        if (!await minio.BucketExistsAsync(new BucketExistsArgs().WithBucket(_bucket), ct))
        {
            await minio.MakeBucketAsync(new MakeBucketArgs().WithBucket(_bucket), ct);
        }

        await minio.PutObjectAsync(new PutObjectArgs()
            .WithBucket(_bucket).WithObject(objectKey)
            .WithStreamData(content).WithObjectSize(size).WithContentType(contentType), ct);
    }

    public async Task<(byte[] Bytes, string ContentType)> DownloadAsync(string objectKey, CancellationToken ct)
    {
        // Images are capped at 5 MB on upload, so buffering in memory is fine.
        using var buffer = new MemoryStream();
        var stat = await minio.GetObjectAsync(new GetObjectArgs()
            .WithBucket(_bucket).WithObject(objectKey)
            .WithCallbackStream((stream, token) => stream.CopyToAsync(buffer, token)), ct);
        return (buffer.ToArray(), stat.ContentType);
    }

    /// <summary>Best effort: runs after the DB commit, so a failure only leaves an orphaned object.</summary>
    public async Task TryDeleteAsync(string objectKey, CancellationToken ct)
    {
        try
        {
            await minio.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(_bucket).WithObject(objectKey), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to delete image {ObjectKey}", objectKey);
        }
    }
}

/// <summary>MinIO only affects images, so it is Degraded (not Unhealthy) when down.</summary>
public sealed class MinioHealthCheck(IMinioClient minio) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await minio.ListBucketsAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, exception: ex);
        }
    }
}
