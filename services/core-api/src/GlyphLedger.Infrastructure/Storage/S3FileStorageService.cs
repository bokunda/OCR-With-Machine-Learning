using GlyphLedger.Application.DTOs;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using GlyphLedger.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Infrastructure.Storage;

/// <summary>
/// Stores document originals and rendered page images in a private S3 bucket, under the same relative paths as
/// <see cref="LocalFileStorageService"/>. Failures surface as <see cref="IOException"/>, as they do for a disk.
/// </summary>
public sealed class S3FileStorageService(IAmazonS3 s3, IOptions<StorageOptions> options) : IFileStorageService
{
    private readonly string _bucket = options.Value.S3.Bucket;

    public static AmazonS3Client CreateClient(S3StorageOptions options) => new(
        new BasicAWSCredentials(options.AccessKey, options.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = options.Endpoint,
            AuthenticationRegion = options.Region,
            ForcePathStyle = true,
            // The SDK's newer default checksums are not accepted by every S3-compatible service.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        });

    public (bool IsValid, ApiError? Error, string DetectedMimeType) ValidateUpload(
        string fileName,
        string? contentType,
        long length,
        Stream headerStream) =>
        FileSignatureValidator.Validate(fileName, length, headerStream);

    public async Task<string> SaveOriginalAsync(
        Guid documentId,
        string extension,
        Stream content,
        CancellationToken ct)
    {
        var path = StoragePaths.Original(documentId, extension);
        if (content.CanSeek)
        {
            content.Position = 0;
        }

        await UploadAsync(path, content, ct);
        return path;
    }

    public async Task<string> SaveRenderedPagePngAsync(
        Guid documentId,
        int pageNumber,
        byte[] pngBytes,
        CancellationToken ct)
    {
        var path = StoragePaths.RenderedPage(documentId, pageNumber);
        using var content = new MemoryStream(pngBytes, writable: false);
        await UploadAsync(path, content, ct);
        return path;
    }

    public async Task<Stream?> OpenReadAsync(string storedRelativePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(storedRelativePath))
        {
            return null;
        }

        return await RunAsync<Stream?>(async () =>
        {
            try
            {
                using var response = await s3.GetObjectAsync(_bucket, storedRelativePath, ct);
                // Read in full (uploads are at most 20 MB), so that a dropped connection cannot cut a response short.
                var buffer = new MemoryStream();
                await response.ResponseStream.CopyToAsync(buffer, ct);
                buffer.Position = 0;
                return buffer;
            }
            catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchKey")
            {
                return null;
            }
        });
    }

    public Task DeleteDocumentFilesAsync(
        Guid documentId,
        IEnumerable<string> storedPaths,
        CancellationToken ct) =>
        RunAsync(async () =>
        {
            var request = new ListObjectsV2Request { BucketName = _bucket, Prefix = StoragePaths.Folder(documentId) };
            ListObjectsV2Response page;
            do
            {
                page = await s3.ListObjectsV2Async(request, ct);
                foreach (var file in page.S3Objects ?? [])
                {
                    await s3.DeleteObjectAsync(_bucket, file.Key, ct);
                }

                request.ContinuationToken = page.NextContinuationToken;
            }
            while (page.IsTruncated == true);

            return true;
        });

    internal Task UploadAsync(string path, Stream content, CancellationToken ct) =>
        RunAsync(() => s3.PutObjectAsync(
            new PutObjectRequest
            {
                BucketName = _bucket,
                Key = path,
                InputStream = content,
                AutoCloseStream = false
            },
            ct));

    private static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is AmazonServiceException or AmazonClientException or HttpRequestException)
        {
            throw new IOException("The file storage did not complete the request.", ex);
        }
    }
}
