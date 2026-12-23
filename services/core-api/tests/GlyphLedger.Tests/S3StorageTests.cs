using System.Reflection;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Tests;

public sealed class S3StorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"glyphledger-s3-test-{Guid.NewGuid():N}");
    private readonly FakeBucket _bucket = new();
    private readonly S3FileStorageService _s3;
    private readonly IOptions<StorageOptions> _options;

    public S3StorageTests()
    {
        _options = Options.Create(new StorageOptions
        {
            Provider = StorageProvider.S3,
            RootPath = _root,
            S3 = new S3StorageOptions { Bucket = FakeBucket.Name }
        });
        _s3 = new S3FileStorageService(_bucket.Client, _options);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Files_AreStoredUnderTheSamePathsAsOnDisk_AndReadBack()
    {
        var local = new LocalFileStorageService(_options, NullLogger<LocalFileStorageService>.Instance);
        var id = Guid.NewGuid();

        var original = await _s3.SaveOriginalAsync(id, "PDF", new MemoryStream([1, 2, 3]), CancellationToken.None);
        var page = await _s3.SaveRenderedPagePngAsync(id, 2, [4, 5], CancellationToken.None);

        Assert.Equal(await local.SaveOriginalAsync(id, "PDF", new MemoryStream([1]), CancellationToken.None), original);
        Assert.Equal(await local.SaveRenderedPagePngAsync(id, 2, [1], CancellationToken.None), page);
        Assert.Equal([1, 2, 3], await ReadAsync(original));
        Assert.Equal([4, 5], await ReadAsync(page));
        Assert.Null(await _s3.OpenReadAsync($"{id:D}/missing.png", CancellationToken.None));
    }

    [Fact]
    public async Task Delete_RemovesEveryFileOfTheDocument_AndNothingElse()
    {
        var (id, other) = (Guid.NewGuid(), Guid.NewGuid());
        await _s3.SaveOriginalAsync(id, ".png", new MemoryStream([1]), CancellationToken.None);
        for (var page = 1; page <= 3; page++)
        {
            await _s3.SaveRenderedPagePngAsync(id, page, [1], CancellationToken.None);
        }

        var kept = await _s3.SaveOriginalAsync(other, ".png", new MemoryStream([1]), CancellationToken.None);

        await _s3.DeleteDocumentFilesAsync(id, [], CancellationToken.None);

        Assert.Equal([kept], _bucket.Files.Keys);
    }

    [Fact]
    public async Task Failure_SurfacesAsIOException()
    {
        _bucket.Fails = true;

        await Assert.ThrowsAsync<IOException>(() => _s3.OpenReadAsync("a/original.png", CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(
            () => _s3.SaveRenderedPagePngAsync(Guid.NewGuid(), 1, [1], CancellationToken.None));
    }

    [Fact]
    public async Task Mover_MovesFilesInUse_KeepsThemOnDiskWhenTheUploadFails_AndIgnoresOrphans()
    {
        await using var factory = new GlyphLedgerTestFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        var local = new LocalFileStorageService(_options, NullLogger<LocalFileStorageService>.Instance);
        var mover = new LocalFilesToS3Mover(db, local, _s3, NullLogger<LocalFilesToS3Mover>.Instance);

        var id = Guid.NewGuid();
        var original = await local.SaveOriginalAsync(id, ".pdf", new MemoryStream([1, 2]), CancellationToken.None);
        var page = await local.SaveRenderedPagePngAsync(id, 1, [3], CancellationToken.None);
        var orphan = await local.SaveOriginalAsync(Guid.NewGuid(), ".pdf", new MemoryStream([9]), CancellationToken.None);

        var user = new User { Id = Guid.NewGuid(), Username = "mover", Email = "mover@glyphledger.local" };
        var folder = new VirtualFolder { Id = Guid.NewGuid(), Name = "Moved", CreatedByUser = user };
        db.Documents.Add(new Document
        {
            Id = id,
            Folder = folder,
            UploadedByUser = user,
            OriginalFileName = "a.pdf",
            MimeType = "application/pdf",
            StoredFilePath = original,
            Pages = [new DocumentPage { Id = Guid.NewGuid(), PageNumber = 1, ImageStoredPath = page }]
        });
        await db.SaveChangesAsync();

        _bucket.Fails = true;
        await Assert.ThrowsAsync<IOException>(() => mover.MoveAsync(CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(_root, original)));
        Assert.True(File.Exists(Path.Combine(_root, page)));

        _bucket.Fails = false;
        await mover.MoveAsync(CancellationToken.None);

        Assert.Equal(new[] { original, page }.Order(), _bucket.Files.Keys.Order());
        Assert.Equal([1, 2], await ReadAsync(original));
        Assert.False(File.Exists(Path.Combine(_root, original)));
        Assert.True(File.Exists(Path.Combine(_root, orphan)));
    }

    [Fact]
    public async Task IncompleteS3Settings_StopTheStart()
    {
        await using var factory = new GlyphLedgerTestFactory();
        await using var configured = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Storage:Provider", "S3");
            builder.UseSetting("Storage:S3:Bucket", "documents");
        });

        var error = Assert.ThrowsAny<Exception>(() => configured.CreateClient());
        Assert.Contains("Storage:S3 needs", error.ToString());
    }

    private async Task<byte[]> ReadAsync(string path)
    {
        await using var stream = await _s3.OpenReadAsync(path, CancellationToken.None);
        Assert.NotNull(stream);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    /// <summary>An in-memory bucket that lists two files at a time, so that paging is exercised.</summary>
    private sealed class FakeBucket
    {
        public const string Name = "test-bucket";

        public FakeBucket()
        {
            Client = DispatchProxy.Create<IAmazonS3, Proxy>();
            ((Proxy)Client).Bucket = this;
        }

        public IAmazonS3 Client { get; }
        public Dictionary<string, byte[]> Files { get; } = [];
        public bool Fails { get; set; }

        private object Handle(string method, object?[] args)
        {
            if (Fails)
            {
                throw new AmazonS3Exception("Unavailable", ErrorType.Receiver, "ServiceUnavailable", "1", default);
            }

            switch (method)
            {
                case nameof(IAmazonS3.PutObjectAsync):
                    var put = (PutObjectRequest)args[0]!;
                    using (var copy = new MemoryStream())
                    {
                        put.InputStream.CopyTo(copy);
                        Files[put.Key] = copy.ToArray();
                    }

                    return Task.FromResult(new PutObjectResponse());
                case nameof(IAmazonS3.GetObjectAsync):
                    return Files.TryGetValue((string)args[1]!, out var bytes)
                        ? Task.FromResult(new GetObjectResponse { ResponseStream = new MemoryStream(bytes) })
                        : throw new AmazonS3Exception("Missing", ErrorType.Sender, "NoSuchKey", "1", default);
                case nameof(IAmazonS3.ListObjectsV2Async):
                    var list = (ListObjectsV2Request)args[0]!;
                    var rest = Files.Keys
                        .Where(k => k.StartsWith(list.Prefix, StringComparison.Ordinal))
                        .Order(StringComparer.Ordinal)
                        .Where(k => string.CompareOrdinal(k, list.ContinuationToken) > 0)
                        .ToList();
                    return Task.FromResult(new ListObjectsV2Response
                    {
                        S3Objects = rest.Take(2).Select(k => new S3Object { Key = k }).ToList(),
                        IsTruncated = rest.Count > 2,
                        NextContinuationToken = rest.Count > 2 ? rest[1] : null
                    });
                case nameof(IAmazonS3.DeleteObjectAsync):
                    Files.Remove((string)args[1]!);
                    return Task.FromResult(new DeleteObjectResponse());
                default:
                    throw new NotSupportedException(method);
            }
        }

        public class Proxy : DispatchProxy
        {
            internal object? Bucket { get; set; }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
                ((FakeBucket)Bucket!).Handle(targetMethod!.Name, args!);
        }
    }
}
