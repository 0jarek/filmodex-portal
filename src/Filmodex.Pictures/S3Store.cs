using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Filmodex.Pictures;

/// <summary>Obrazki w S3, także na serwerze w sieci domowej. Bucket ma być prywatny: portal nie tworzy żadnych linków do niego.</summary>
public sealed class S3Store : IPictureStore
{
    private readonly AmazonS3Client _client;
    private readonly S3Options _options;

    public S3Store(S3Options options)
    {
        _options = options;
        _client = new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), new AmazonS3Config
        {
            ServiceURL = options.Address.ToString(), AuthenticationRegion = options.Region,
            // Serwer w domu zwykle nie ma osobnej domeny na każdy bucket.
            ForcePathStyle = true,
            // Nowsze sumy kontrolne Amazona nie działają na części innych serwerów. Skrót i tak sprawdzamy sami.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED, ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = TimeSpan.FromSeconds(8), ConnectTimeout = TimeSpan.FromSeconds(4), MaxErrorRetry = 1, MaxConnectionsPerServer = 16, AllowAutoRedirect = false,
        });
    }

    public string Kind => "s3";

    public Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken) => GuardAsync(async () =>
    {
        try
        {
            using var response = await _client.GetObjectAsync(_options.Bucket, name, cancellationToken);
            using var memory = new MemoryStream();
            await response.ResponseStream.CopyToAsync(memory, cancellationToken);
            return memory.ToArray();
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound && exception.ErrorCode != "NoSuchBucket")
        {
            return null;
        }
    }, cancellationToken);

    // Obiekt w S3 widać dopiero po zapisaniu całego, więc plik tymczasowy nie jest potrzebny.
    public Task WriteAsync(string name, byte[] data, CancellationToken cancellationToken) => GuardAsync(() => _client.PutObjectAsync(new PutObjectRequest
    {
        BucketName = _options.Bucket, Key = name, InputStream = new MemoryStream(data), UseChunkEncoding = false,
        ContentType = name == PictureName.Marker ? "text/plain" : "image/webp",
    }, cancellationToken), cancellationToken);

    public Task DeleteAsync(string name, CancellationToken cancellationToken) => GuardAsync(() => _client.DeleteObjectAsync(_options.Bucket, name, cancellationToken), cancellationToken);

    public Task<List<StoredPicture>> ListAsync(CancellationToken cancellationToken) => GuardAsync(async () =>
    {
        var found = new List<StoredPicture>();
        var request = new ListObjectsV2Request { BucketName = _options.Bucket };
        ListObjectsV2Response page;
        do
        {
            page = await _client.ListObjectsV2Async(request, cancellationToken);
            foreach (var item in page.S3Objects ?? [])
                if (PictureName.Sha256Of(item.Key) is { } sha256) found.Add(new StoredPicture(sha256, item.Size ?? 0));
            request.ContinuationToken = page.NextContinuationToken;
        }
        while (page.IsTruncated == true);
        return found;
    }, cancellationToken);

    private async Task<T> GuardAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await work();
        }
        catch (AmazonS3Exception exception)
        {
            var code = exception.ErrorCode == "NoSuchBucket" ? "no_bucket" : exception.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized ? "denied"
                : exception.StatusCode == HttpStatusCode.InsufficientStorage || exception.ErrorCode is "XMinioStorageFull" or "QuotaExceeded" ? "full" : "unavailable";
            throw new PictureStoreException(code, $"S3 {_options.Address}, bucket {_options.Bucket}: {exception.ErrorCode} {exception.Message}", exception);
        }
        catch (Exception exception) when (exception is AmazonClientException or HttpRequestException or IOException or WebException or TimeoutException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new PictureStoreException("unavailable", $"S3 {_options.Address} nie odpowiada: {exception.Message}", exception);
        }
    }

    public void Dispose() => _client.Dispose();
}
