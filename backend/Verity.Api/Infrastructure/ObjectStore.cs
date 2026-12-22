using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Verity.Api.Infrastructure;

public interface IObjectStore
{
    /// <summary>A short-lived URL that allows one PUT of exactly this many bytes to exactly this path. It can't replace a file.</summary>
    string SignUpload(string path, long sizeBytes, TimeSpan lifetime);

    /// <returns>The stored file, or null if nothing has been uploaded to that path.</returns>
    Task<Stream?> OpenAsync(string path, CancellationToken ct);
}

/// <summary>Supabase Storage through its S3 endpoint. These keys bypass Storage's access rules, so they stay in this class.</summary>
public sealed class SupabaseObjectStore(IConfiguration config) : IObjectStore, IDisposable
{
    public const string Bucket = "verity-data";
    public const string ContentType = "text/csv";

    private readonly AmazonS3Client _s3 = new(
        new BasicAWSCredentials(config.Required("SUPABASE_S3_ACCESS_KEY_ID"), config.Required("SUPABASE_S3_SECRET_ACCESS_KEY")),
        new AmazonS3Config
        {
            ServiceURL = config.Required("SUPABASE_S3_ENDPOINT"),
            AuthenticationRegion = config.Required("SUPABASE_S3_REGION"),
            ForcePathStyle = true,
            Timeout = TimeSpan.FromSeconds(60),
            MaxErrorRetry = 2,
        });

    public string SignUpload(string path, long sizeBytes, TimeSpan lifetime)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = Bucket,
            Key = path,
            Verb = HttpVerb.PUT,
            ContentType = ContentType,
            Expires = DateTime.UtcNow.Add(lifetime),
        };
        request.Headers.ContentLength = sizeBytes; // signed, so a different size is refused
        request.Headers["If-None-Match"] = "*"; // signed too: once a file is stored, the same URL gets 412
        return _s3.GetPreSignedURL(request);
    }

    public async Task<Stream?> OpenAsync(string path, CancellationToken ct)
    {
        try
        {
            return (await _s3.GetObjectAsync(Bucket, path, ct)).ResponseStream;
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose() => _s3.Dispose();
}
