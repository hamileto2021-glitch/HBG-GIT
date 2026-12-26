using Microsoft.Extensions.Configuration;
using Amazon.S3;
using Amazon.S3.Model;
using CSM.Application.Common.Storage;

namespace CSM.Infrastructure.Storage;

public sealed class CloudflareR2ObjectStorage : IPrivateObjectStorage
{
    private readonly IAmazonS3 _client;
    private readonly string _bucketName;

    public CloudflareR2ObjectStorage(
        IAmazonS3 client,
        IConfiguration configuration)
    {
        _client = client;

        _bucketName = configuration["R2:BucketName"]
            ?? throw new InvalidOperationException(
                "R2:BucketName is not configured.");

        if (string.IsNullOrWhiteSpace(_bucketName))
            throw new InvalidOperationException(
                "R2:BucketName cannot be empty.");
    }

    public async Task UploadAsync(
        string objectKey,
        Stream content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        ValidateObjectKey(objectKey);

        if (!content.CanRead)
            throw new ArgumentException(
                "The upload stream must be readable.",
                nameof(content));

        var request = new PutObjectRequest
        {
            BucketName = _bucketName,
            Key = objectKey,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false
        };

        await _client.PutObjectAsync(request, cancellationToken);
    }

    public async Task<byte[]?> DownloadAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        ValidateObjectKey(objectKey);

        try
        {
            using var response = await _client.GetObjectAsync(
                _bucketName,
                objectKey,
                cancellationToken);

            await using var output = new MemoryStream();
            await response.ResponseStream.CopyToAsync(
                output,
                cancellationToken);

            return output.ToArray();
        }
        catch (AmazonS3Exception ex)
            when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        ValidateObjectKey(objectKey);

        await _client.DeleteObjectAsync(
            _bucketName,
            objectKey,
            cancellationToken);
    }

    private static void ValidateObjectKey(string objectKey)
    {
        if (string.IsNullOrWhiteSpace(objectKey) ||
            objectKey.StartsWith('/') ||
            objectKey.Contains(".."))
        {
            throw new ArgumentException(
                "The object key is invalid.",
                nameof(objectKey));
        }
    }
}
