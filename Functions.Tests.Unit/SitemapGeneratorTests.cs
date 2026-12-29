namespace Functions.Tests.Unit;

using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Functions.Churches;
using Functions.Churches.Publishing;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Configuration;
using Moq;
using static Functions.Tests.Unit.SitemapProtocolFixtureConstants;

[Trait("Category", "Unit")]
public sealed class SitemapGeneratorTests
{
    private const int FirstChunkNumber = 1;

    private static readonly string BaseUrl = Generated.NewWebsite();

    private static readonly string SlugPrefix = $"church{Guid.NewGuid():N}-";

    private static readonly DateTimeOffset ChurchUpdatedAt = Generated.NewUtcTimestamp();

    private static readonly CultureInfo NonGregorianCalendarCulture = CultureInfo.GetCultureInfo(ThaiBuddhistCalendarCultureName);

    [Fact]
    public void Constructor_WhenBaseUrlNotConfigured_Throws()
    {
        // Arrange
        var blobFactoryMock = new Mock<IAzureClientFactory<BlobServiceClient>>(MockBehavior.Strict);
        blobFactoryMock
            .Setup(f => f.CreateClient(AzureClientNames.Crgolden))
            .Returns(new Mock<BlobServiceClient>(MockBehavior.Strict).Object);

        // Act
        var exception = Record.Exception(() => new SitemapGenerator(
            new FakeDbConnection(),
            blobFactoryMock.Object,
            new ConfigurationBuilder().AddInMemoryCollection([new(ChurchSettingKeys.ChurchesBaseUrl, null)]).Build()));

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
    }

    [Fact]
    public void Constructor_WhenBaseUrlConfigured_Succeeds()
    {
        // Arrange
        var blobFactoryMock = new Mock<IAzureClientFactory<BlobServiceClient>>(MockBehavior.Strict);
        blobFactoryMock
            .Setup(f => f.CreateClient(AzureClientNames.Crgolden))
            .Returns(new Mock<BlobServiceClient>(MockBehavior.Strict).Object);

        // Act
        var exception = Record.Exception(() => new SitemapGenerator(
            new FakeDbConnection(),
            blobFactoryMock.Object,
            new ConfigurationBuilder().AddInMemoryCollection([new(ChurchSettingKeys.ChurchesBaseUrl, BaseUrl)]).Build()));

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public async Task Run_WhenChunkExactlyFull_UploadsSingleGzippedChunkAndIndexReferencingChurchesBaseUrl()
    {
        // Arrange
        var churchesFillingOneChunk = SitemapGenerator.UrlsPerChunk - 1;
        var lastChurchIndex = churchesFillingOneChunk - 1;
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(BuildSlugTable(churchesFillingOneChunk)));

        var (containerMock, uploads, _) = BuildContainer([]);
        var sitemapGenerator = BuildGenerator(connection, containerMock);

        // Act
        await sitemapGenerator.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        var chunkUploads = uploads.Where(u => u.BlobName.StartsWith(SitemapGenerator.ChunkPrefix, StringComparison.Ordinal)).ToList();
        var indexUpload = Assert.Single(uploads, u => string.Equals(u.BlobName, SitemapGenerator.IndexBlobName, StringComparison.Ordinal));

        var chunkUpload = Assert.Single(chunkUploads);
        Assert.Equal(ChunkBlobName(FirstChunkNumber), chunkUpload.BlobName);
        Assert.Equal(SitemapGenerator.GzipContentType, chunkUpload.ContentType);
        var chunkXml = Gunzip(chunkUpload.Bytes);
        Assert.Equal(SitemapGenerator.UrlsPerChunk, CountOccurrences(chunkXml, SitemapGenerator.UrlElement));
        Assert.Contains(HomepageEntry(), chunkXml, StringComparison.Ordinal);
        Assert.Contains(
            Markup.Element(LocElement, ChurchUrl(lastChurchIndex)) + Markup.Element(LastModElement, Lastmod(ChurchUpdatedAt)),
            chunkXml,
            StringComparison.Ordinal);

        Assert.Equal(SitemapGenerator.XmlContentType, indexUpload.ContentType);
        var indexXml = Encoding.UTF8.GetString(indexUpload.Bytes);
        Assert.Equal(ElementCountConstants.Single, CountOccurrences(indexXml, SitemapGenerator.SitemapElement));
        Assert.Contains(ChunkLocation(FirstChunkNumber), indexXml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_WhenChunkOverflowsByOne_UploadsTwoChunksAndIndexReferencingBoth()
    {
        // Arrange
        var churchesOverflowingOneChunk = SitemapGenerator.UrlsPerChunk;
        var overflowChurchIndex = churchesOverflowingOneChunk - 1;
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(BuildSlugTable(churchesOverflowingOneChunk)));

        var (containerMock, uploads, _) = BuildContainer([]);
        var sitemapGenerator = BuildGenerator(connection, containerMock);

        // Act
        await sitemapGenerator.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        var chunkUploads = uploads.Where(u => u.BlobName.StartsWith(SitemapGenerator.ChunkPrefix, StringComparison.Ordinal))
            .OrderBy(u => u.BlobName, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(ChunksFor(churchesOverflowingOneChunk), chunkUploads.Count);

        var firstChunkXml = Gunzip(chunkUploads[0].Bytes);
        Assert.Equal(SitemapGenerator.UrlsPerChunk, CountOccurrences(firstChunkXml, SitemapGenerator.UrlElement));

        var secondChunkXml = Gunzip(chunkUploads[1].Bytes);
        Assert.Equal(ElementCountConstants.Single, CountOccurrences(secondChunkXml, SitemapGenerator.UrlElement));
        Assert.Contains(Markup.Element(LocElement, ChurchUrl(overflowChurchIndex)), secondChunkXml, StringComparison.Ordinal);

        var indexUpload = Assert.Single(uploads, u => string.Equals(u.BlobName, SitemapGenerator.IndexBlobName, StringComparison.Ordinal));
        var indexXml = Encoding.UTF8.GetString(indexUpload.Bytes);
        var expectedChunkCount = ChunksFor(churchesOverflowingOneChunk);
        Assert.Equal(expectedChunkCount, CountOccurrences(indexXml, SitemapGenerator.SitemapElement));
        Assert.All(
            Enumerable.Range(1, expectedChunkCount),
            chunkNumber => Assert.Contains(ChunkLocation(chunkNumber), indexXml, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_WhenNoActiveChurches_UploadsSingleChunkWithHomepageOnly()
    {
        // Arrange
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(BuildSlugTable(ElementCountConstants.None)));

        var (containerMock, uploads, _) = BuildContainer([]);
        var sitemapGenerator = BuildGenerator(connection, containerMock);

        // Act
        await sitemapGenerator.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        var chunkUpload = Assert.Single(uploads, u => string.Equals(u.BlobName, ChunkBlobName(FirstChunkNumber), StringComparison.Ordinal));
        var chunkXml = Gunzip(chunkUpload.Bytes);
        Assert.Equal(ElementCountConstants.Single, CountOccurrences(chunkXml, SitemapGenerator.UrlElement));
        Assert.Contains(HomepageEntry(), chunkXml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_WhenPreviousRunHadMoreChunks_DeletesOrphanedChunksBeyondCurrentCount()
    {
        // Arrange
        var previousChunkCount = Generated.NewPreviousSitemapChunkCount();
        var currentChunkCount = ChunksFor(ElementCountConstants.None);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(BuildSlugTable(ElementCountConstants.None)));

        var (containerMock, _, deleted) = BuildContainer(
            [.. Enumerable.Range(1, previousChunkCount).Select(ChunkBlobName)]);
        var sitemapGenerator = BuildGenerator(connection, containerMock);

        // Act
        await sitemapGenerator.Run(new TimerInfo(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            Enumerable.Range(currentChunkCount + 1, previousChunkCount - currentChunkCount)
                .Select(ChunkBlobName)
                .OrderBy(n => n, StringComparer.Ordinal),
            deleted.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Run_WhenServerCultureUsesANonGregorianCalendar_WritesGregorianLastmodInChunkAndIndex()
    {
        // Arrange
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(BuildSlugTable(ElementCountConstants.Single)));
        var (containerMock, uploads, _) = BuildContainer([]);
        var sitemapGenerator = BuildGenerator(connection, containerMock);
        var expectedChurchLastmod = ChurchUpdatedAt.ToString(SitemapGenerator.LastModDateFormat, CultureInfo.InvariantCulture);
        var expectedTodayLastmod = DateTimeOffset.UtcNow.ToString(SitemapGenerator.LastModDateFormat, CultureInfo.InvariantCulture);

        // Act
        await RunUnderCultureAsync(sitemapGenerator, NonGregorianCalendarCulture);

        // Assert
        Assert.NotEqual(
            expectedChurchLastmod,
            ChurchUpdatedAt.ToString(SitemapGenerator.LastModDateFormat, NonGregorianCalendarCulture));

        var chunkXml = Gunzip(Assert.Single(uploads, u => string.Equals(u.BlobName, ChunkBlobName(FirstChunkNumber), StringComparison.Ordinal)).Bytes);
        Assert.Contains(Markup.Element(LastModElement, expectedTodayLastmod), chunkXml, StringComparison.Ordinal);
        Assert.Contains(Markup.Element(LastModElement, expectedChurchLastmod), chunkXml, StringComparison.Ordinal);

        var indexXml = Encoding.UTF8.GetString(
            Assert.Single(uploads, u => string.Equals(u.BlobName, SitemapGenerator.IndexBlobName, StringComparison.Ordinal)).Bytes);
        Assert.Contains(Markup.Element(LastModElement, expectedTodayLastmod), indexXml, StringComparison.Ordinal);
    }

    private static async Task RunUnderCultureAsync(SitemapGenerator sitemapGenerator, CultureInfo culture)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            await sitemapGenerator.Run(new TimerInfo(), TestContext.Current.CancellationToken);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static int ChunksFor(int churchCount) =>
        (churchCount + SitemapGenerator.UrlsPerChunk) / SitemapGenerator.UrlsPerChunk;

    private static string Lastmod(DateTimeOffset instant) =>
        instant.ToString(SitemapGenerator.LastModDateFormat, CultureInfo.InvariantCulture);

    private static string HomepageEntry() =>
        Markup.Element(LocElement, $"{BaseUrl}/") + Markup.Element(LastModElement, Lastmod(DateTimeOffset.UtcNow));

    private static string ChurchUrl(int churchIndex) => $"{BaseUrl}/{SitemapGenerator.ChurchPagePath}/{Slug(churchIndex)}";

    private static string ChunkLocation(int chunkNumber) => Markup.Element(LocElement, $"{BaseUrl}/{ChunkBlobName(chunkNumber)}");

    private static string ChunkBlobName(int chunkNumber) => $"{SitemapGenerator.ChunkPrefix}{chunkNumber}{SitemapGenerator.ChunkSuffix}";

    private static string Slug(int churchIndex) => $"{SlugPrefix}{churchIndex:D6}";

    private static SitemapGenerator BuildGenerator(FakeDbConnection connection, Mock<BlobContainerClient> containerMock)
    {
        var blobServiceClientMock = new Mock<BlobServiceClient>(MockBehavior.Strict);
        blobServiceClientMock.Setup(s => s.GetBlobContainerClient(BlobContainerNames.StaticWebsite)).Returns(containerMock.Object);

        var blobFactoryMock = new Mock<IAzureClientFactory<BlobServiceClient>>(MockBehavior.Strict);
        blobFactoryMock.Setup(f => f.CreateClient(AzureClientNames.Crgolden)).Returns(blobServiceClientMock.Object);

        return new SitemapGenerator(
            connection,
            blobFactoryMock.Object,
            new ConfigurationBuilder().AddInMemoryCollection([new(ChurchSettingKeys.ChurchesBaseUrl, BaseUrl)]).Build());
    }

    private static (Mock<BlobContainerClient> Container, List<CapturedUpload> Uploads, List<string> Deleted) BuildContainer(
        IReadOnlyList<string> existingChunkBlobNames)
    {
        var uploads = new List<CapturedUpload>();
        var deleted = new List<string>();
        var blobClientMocks = new Dictionary<string, Mock<BlobClient>>(StringComparer.Ordinal);

        Mock<BlobClient> GetOrCreateBlobClientMock(string blobName)
        {
            if (blobClientMocks.TryGetValue(blobName, out var existingMock))
            {
                return existingMock;
            }

            var blobClientMock = new Mock<BlobClient>(MockBehavior.Strict);
            blobClientMock
                .Setup(b => b.UploadAsync(It.IsAny<Stream>(), It.IsAny<BlobUploadOptions>(), It.IsAny<CancellationToken>()))
                .Callback<Stream, BlobUploadOptions, CancellationToken>((stream, options, _) =>
                {
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    uploads.Add(new CapturedUpload(blobName, options.HttpHeaders?.ContentType, buffer.ToArray()));
                })
                .ReturnsAsync(Mock.Of<Response<BlobContentInfo>>(MockBehavior.Strict));
            blobClientMock
                .Setup(b => b.DeleteIfExistsAsync(It.IsAny<DeleteSnapshotsOption>(), It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()))
                .Callback(() => deleted.Add(blobName))
                .ReturnsAsync(Mock.Of<Response<bool>>(MockBehavior.Strict));
            blobClientMocks[blobName] = blobClientMock;
            return blobClientMock;
        }

        var containerMock = new Mock<BlobContainerClient>(MockBehavior.Strict);
        containerMock.Setup(c => c.GetBlobClient(It.IsAny<string>())).Returns<string>(name => GetOrCreateBlobClientMock(name).Object);
        containerMock
            .Setup(c => c.GetBlobsAsync(It.IsAny<BlobTraits>(), It.IsAny<BlobStates>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(new FakeAsyncPageable<BlobItem>(existingChunkBlobNames.Select(n => BlobsModelFactory.BlobItem(name: n)).ToList()));

        return (containerMock, uploads, deleted);
    }

    private static DataTable BuildSlugTable(int count)
    {
        var table = FakeResultSet.WithColumns(
            typeof(string),
            typeof(DateTimeOffset));
        for (var i = 0; i < count; i++)
        {
            table.Rows.Add(Slug(i), ChurchUpdatedAt);
        }

        return table;
    }

    private static string Gunzip(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int CountOccurrences(string haystack, string needle) =>
        haystack.Split(needle).Length - 1;
}
