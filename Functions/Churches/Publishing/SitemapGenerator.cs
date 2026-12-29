namespace Functions.Churches.Publishing;

using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Functions.Extensions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Configuration;

public class SitemapGenerator
{
    internal const int UrlsPerChunk = 50_000;
    internal const string ChunkPrefix = "sitemaps/sitemap-";
    internal const string ChunkSuffix = ".xml.gz";
    internal const string IndexBlobName = "sitemap-index.xml";
    internal const string GzipContentType = "application/gzip";
    internal const string XmlContentType = "application/xml";
    internal const string UrlElement = "<url>";
    internal const string SitemapElement = "<sitemap>";
    internal const string LastModDateFormat = "yyyy-MM-dd";
    internal const string ChurchPagePath = "churches";
    internal const string Schedule = "0 0 3 * * *";
    private const string XmlDeclaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";
    private const string UrlSetOpening = "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">";
    private const string UrlSetClosing = "</urlset>";
    private const string UrlEntryFormat = "  " + UrlElement + "<loc>{0}</loc><lastmod>{1}</lastmod><changefreq>{2}</changefreq></url>";
    private const string HomePageChangeFrequency = "daily";
    private const string ChurchPageChangeFrequency = "weekly";
    private const string IndexOpening = "<sitemapindex xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">";
    private const string IndexClosing = "</sitemapindex>";
    private const string IndexEntryOpening = "  " + SitemapElement;
    private const string IndexEntryLocationFormat = "    <loc>{0}</loc>";
    private const string IndexEntryLastModifiedFormat = "    <lastmod>{0}</lastmod>";
    private const string IndexEntryClosing = "  </sitemap>";
    private const string ActiveChurchPagesSql = "SELECT [Slug], [UpdatedAt] FROM [dbo].[Churches] WHERE [IsActive] = 1 ORDER BY [Slug] ASC";

    private readonly BlobServiceClient _blobServiceClient;
    private readonly DbConnection _dbConnection;
    private readonly Uri _baseUrl;

    public SitemapGenerator(
        DbConnection dbConnection,
        IAzureClientFactory<BlobServiceClient> blobServiceClientFactory,
        IConfiguration configuration)
    {
        _blobServiceClient = blobServiceClientFactory.CreateClient(AzureClientNames.Crgolden);
        _dbConnection = dbConnection;
        _baseUrl = configuration.GetRequired<Uri>(ChurchSettingKeys.ChurchesBaseUrl);
    }

    [Function(nameof(SitemapGenerator))]
    public async Task Run(
        [TimerTrigger(Schedule)] TimerInfo timer,
        CancellationToken cancellationToken = default)
    {
        if (_dbConnection.State == ConnectionState.Closed)
        {
            await _dbConnection.OpenAsync(cancellationToken);
        }

        var blobContainerClient = _blobServiceClient.GetBlobContainerClient(BlobContainerNames.StaticWebsite);
        var chunkCount = await WriteChunksAsync(blobContainerClient, cancellationToken);
        await WriteIndexAsync(blobContainerClient, chunkCount, cancellationToken);
        await DeleteOrphanedChunksAsync(blobContainerClient, chunkCount, cancellationToken);
    }

    private static string UrlEntry(string location, string lastModified, string changeFrequency) =>
        string.Format(CultureInfo.InvariantCulture, UrlEntryFormat, location, lastModified, changeFrequency);

    private static StringBuilder StartChunk()
    {
        var xml = new StringBuilder();
        xml.AppendLine(XmlDeclaration);
        xml.AppendLine(UrlSetOpening);
        return xml;
    }

    private static async Task UploadChunkAsync(
        BlobContainerClient blobContainerClient,
        int chunkNumber,
        StringBuilder xml,
        CancellationToken cancellationToken)
    {
        xml.AppendLine(UrlSetClosing);

        using var gzipStream = new MemoryStream();
        await using (var gzip = new GZipStream(gzipStream, CompressionLevel.Optimal, leaveOpen: true))
        await using (var writer = new StreamWriter(gzip, Encoding.UTF8))
        {
            await writer.WriteAsync(xml, cancellationToken);
        }

        gzipStream.Position = 0;
        var blobClient = blobContainerClient.GetBlobClient($"{ChunkPrefix}{chunkNumber}{ChunkSuffix}");
        var blobUploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = GzipContentType,
            },
        };
        await blobClient.UploadAsync(gzipStream, blobUploadOptions, cancellationToken);
    }

    private static bool IsOrphanedChunk(string blobName, int chunkCount)
    {
        var numberSpan = blobName.AsSpan(ChunkPrefix.Length, blobName.Length - ChunkPrefix.Length - ChunkSuffix.Length);
        return int.TryParse(numberSpan, out var blobChunkNumber) && blobChunkNumber > chunkCount;
    }

    private static async Task DeleteOrphanedChunksAsync(
        BlobContainerClient blobContainerClient,
        int chunkCount,
        CancellationToken cancellationToken)
    {
        var orphanedBlobNames = await blobContainerClient
            .GetBlobsAsync(BlobTraits.None, BlobStates.None, ChunkPrefix, cancellationToken)
            .Select(blobItem => blobItem.Name)
            .Where(blobName => IsOrphanedChunk(blobName, chunkCount))
            .ToListAsync(cancellationToken);

        foreach (var blobName in orphanedBlobNames)
        {
            await blobContainerClient.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }
    }

    private async Task<int> WriteChunksAsync(BlobContainerClient blobContainerClient, CancellationToken cancellationToken)
    {
        var baseUrl = _baseUrl.ToString().TrimEnd('/');

        await using var dbCommand = _dbConnection.CreateCommand();
        dbCommand.CommandText = ActiveChurchPagesSql;
        await using var reader = await dbCommand.ExecuteReaderAsync(cancellationToken);

        var today = DateTimeOffset.UtcNow.ToString(LastModDateFormat, CultureInfo.InvariantCulture);
        var chunkNumber = 1;
        var urlsInChunk = 0;
        var xml = StartChunk();
        xml.AppendLine(UrlEntry($"{baseUrl}/", today, HomePageChangeFrequency));
        urlsInChunk++;

        while (await reader.ReadAsync(cancellationToken))
        {
            if (urlsInChunk == UrlsPerChunk)
            {
                await UploadChunkAsync(blobContainerClient, chunkNumber, xml, cancellationToken);
                chunkNumber++;
                urlsInChunk = 0;
                xml = StartChunk();
            }

            var slug = (string)reader[0];
            var updatedAt = reader.GetFieldValue<DateTimeOffset>(1).ToString(LastModDateFormat, CultureInfo.InvariantCulture);
            xml.AppendLine(UrlEntry($"{baseUrl}/{ChurchPagePath}/{slug}", updatedAt, ChurchPageChangeFrequency));
            urlsInChunk++;
        }

        await UploadChunkAsync(blobContainerClient, chunkNumber, xml, cancellationToken);
        return chunkNumber;
    }

    private async Task WriteIndexAsync(BlobContainerClient blobContainerClient, int chunkCount, CancellationToken cancellationToken)
    {
        var baseUrl = _baseUrl.ToString().TrimEnd('/');
        var lastmod = DateTimeOffset.UtcNow.ToString(LastModDateFormat, CultureInfo.InvariantCulture);

        var xml = new StringBuilder();
        xml.AppendLine(XmlDeclaration);
        xml.AppendLine(IndexOpening);
        for (var i = 1; i <= chunkCount; i++)
        {
            xml.AppendLine(IndexEntryOpening);
            xml.AppendFormat(CultureInfo.InvariantCulture, IndexEntryLocationFormat, $"{baseUrl}/{ChunkPrefix}{i}{ChunkSuffix}").AppendLine();
            xml.AppendFormat(CultureInfo.InvariantCulture, IndexEntryLastModifiedFormat, lastmod).AppendLine();
            xml.AppendLine(IndexEntryClosing);
        }

        xml.AppendLine(IndexClosing);

        var blobClient = blobContainerClient.GetBlobClient(IndexBlobName);
        var blobUploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = XmlContentType,
            },
        };
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml.ToString()));
        await blobClient.UploadAsync(stream, blobUploadOptions, cancellationToken);
    }
}
