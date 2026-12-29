namespace Functions.Tests.Unit;

using System.Data;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Functions.Curator;
using Functions.Curator.Enrichment;
using Functions.Curator.OpenCritic;
using Functions.Curator.Psn;
using Functions.Curator.Rawg;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Net.Http.Headers;
using static Shared.Testing.Generated;

[Trait("Category", "Unit")]
public sealed class EnrichmentOrchestrationServiceTests
{
    private static readonly PublisherTierRuleSet NoTierRules = PublisherTierRuleSet.Prepare([]);

    private static readonly JsonSerializerOptions RawgWireFormat =
        new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static TheoryData<int> EveryUtcHour() => [.. Enumerable.Range(0, TimeSpan.HoursPerDay)];

    [Fact]
    public async Task EnrichGameAsync_WhenPsnAndRawgBothProvidePublisher_PsnPublisherWins()
    {
        // Arrange
        var rawgPublisherName = NewPublisher();
        var psnPublisherName = NewPublisher();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Publishers = Named(rawgPublisherName) })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache(), publisher: psnPublisherName));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(psnPublisherName, result.Publisher);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnPublisherIsBlank_FallsBackToRawgRatherThanStayingBlank()
    {
        // Arrange
        var rawgPublisherName = NewPublisher();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Publishers = Named(rawgPublisherName) })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache(), publisher: Generated.NewBlank()));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(rawgPublisherName, result.Publisher);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnEsrbAuthorityMatchesButContentRatingIsBlank_FallsBackToRawg()
    {
        // Arrange
        var rawgEsrbRating = NewContentRating();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { EsrbRating = new RawgNamed { Name = rawgEsrbRating } })));
        dataSource.Enqueue(PsnCatalogCacheRow(
            new PsnCatalogCache { RatingAuthority = EnrichmentOrchestrationService.EsrbAuthority },
            contentRating: Generated.NewBlank()));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(rawgEsrbRating, result.Esrb);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnRatingAuthorityIsEsrb_PsnContentRatingWinsOverRawg()
    {
        // Arrange
        var rawgEsrbRating = NewContentRating();
        var psnContentRating = NewContentRating();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { EsrbRating = new RawgNamed { Name = rawgEsrbRating } })));
        dataSource.Enqueue(PsnCatalogCacheRow(
            new PsnCatalogCache { RatingAuthority = EnrichmentOrchestrationService.EsrbAuthority },
            contentRating: psnContentRating));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(psnContentRating, result.Esrb);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnRatingAuthorityIsNotEsrb_EsrbFallsBackToRawg()
    {
        // Arrange
        var rawgEsrbRating = NewContentRating();
        var psnContentRating = NewContentRating();
        var nonEsrbAuthority = NewRatingAuthority();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { EsrbRating = new RawgNamed { Name = rawgEsrbRating } })));
        dataSource.Enqueue(PsnCatalogCacheRow(
            new PsnCatalogCache { RatingAuthority = nonEsrbAuthority },
            contentRating: psnContentRating));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(rawgEsrbRating, result.Esrb);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnStatesMultiplayerIsFalse_ItWinsOverARawgMultiplayerTag()
    {
        // Arrange
        var multiplayerKeywordTag = EnrichmentOrchestrationService.MultiplayerKeywords[0];
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Tags = Named(multiplayerKeywordTag) })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { Multiplayer = false }));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.Multiplayer);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnGenresArePresent_TheyWinOverRawgGenres()
    {
        // Arrange
        var rawgGenreName = NewGenre();
        var primaryPsnGenre = NewGenre();
        var secondaryPsnGenre = NewGenre();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Genres = Named(rawgGenreName) })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { Genres = [primaryPsnGenre, secondaryPsnGenre] }));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(primaryPsnGenre, result.Genre);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnReleaseDateIsPresent_ItsYearWinsOverARawgDate()
    {
        // Arrange
        var rawgReleasedText = NewRawgReleasedText();
        var psnReleaseDate = NewReleaseDate();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Released = rawgReleasedText })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { ReleaseDate = psnReleaseDate }));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(psnReleaseDate.Year, result.ReleaseYear);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenAFreshPsnLookupReturnsAFullUtcTimestamp_CachesOnlyTheDatePart()
    {
        // Arrange
        var releaseDate = NewReleaseDate();
        var releaseTimestamp = new DateTimeOffset(releaseDate.ToDateTime(NewTimeOfDay()), TimeSpan.Zero);
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        dataSource.Enqueue(FakeDbCommand.ThatAffectsOneRow());
        dataSource.Enqueue(EmptyReader());
        var concept = new TitleConcept
        {
            ConceptId = NewConceptId(),
            ReleaseDate = releaseTimestamp,
        };
        var (service, credentials) = NewService(dataSource, catalogClient: new FakeCatalogClient(concept));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(releaseDate.Year, result.ReleaseYear);
        var cacheWrite = dataSource.ExecutedCommands.Single(command => command.ExecutedSql.Contains("INSERT INTO psn_catalog_cache", StringComparison.Ordinal));
        Assert.Equal(releaseDate, cacheWrite.Parameters[CuratorSqlParameters.ReleaseDate].Value);
    }

    [Theory]
    [MemberData(nameof(EveryUtcHour))]
    public async Task EnrichGameAsync_TruncatesThePsnReleaseDateInUtc_NotInTheHostTimeZone(int utcHour)
    {
        // Arrange
        var releaseDate = Generated.NewReleaseDate();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        dataSource.Enqueue(FakeDbCommand.ThatAffectsOneRow());
        dataSource.Enqueue(EmptyReader());
        var concept = new TitleConcept
        {
            ConceptId = NewConceptId(),
            ReleaseDate = new DateTimeOffset(
                releaseDate.ToDateTime(TimeOnly.FromTimeSpan(TimeSpan.FromHours(utcHour))),
                TimeSpan.Zero),
        };
        var (service, credentials) = NewService(dataSource, catalogClient: new FakeCatalogClient(concept));

        // Act
        await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        var cacheWrite = dataSource.ExecutedCommands.Single(command => command.ExecutedSql.Contains("INSERT INTO psn_catalog_cache", StringComparison.Ordinal));
        Assert.Equal(releaseDate, cacheWrite.Parameters[CuratorSqlParameters.ReleaseDate].Value);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenNeitherSourceCarriesAReleaseDate_LeavesTheReleaseYearUnset()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var (service, credentials) = NewService(new FakeDbDataSource());

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result.ReleaseYear);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenCachedPsnEntryHasNullConceptFetchedAt_ResolvesAFreshLookupInsteadOfSkippingIt()
    {
        // Arrange
        var freshStarRating = NewStarRating();
        var freshPublisherName = NewPublisher();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { IncludeConceptFetchedAt = false }));
        dataSource.Enqueue(FakeDbCommand.ThatAffectsOneRow());
        dataSource.Enqueue(EmptyReader());
        var catalogClient = new FakeCatalogClient(
            new TitleConcept { ConceptId = NewConceptId(), StarRating = freshStarRating, Publisher = freshPublisherName });
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ElementCountConstants.Single, catalogClient.CallCount);
        Assert.Equal(freshStarRating, result.PsnRating);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenCachedPsnEntryHasAConceptFetchedAt_UsesTheCacheWithoutCallingTheCatalogClient()
    {
        // Arrange
        var cachedStarRating = NewStarRating();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache
        {
            StarRating = cachedStarRating,
            ConceptFetchedAt = DateTimeOffset.UtcNow,
        }));
        dataSource.Enqueue(EmptyReader());
        var catalogClient = new FakeCatalogClient(NotCalled());
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ElementCountConstants.None, catalogClient.CallCount);
        Assert.Equal(cachedStarRating, result.PsnRating);
    }

    [Fact]
    public async Task EnrichGameAsync_DoesNotReportRawgAsAttempted_WhenTheRequestNeverReachedIt()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(
                StubHttpMessageHandler.Throws(new HttpRequestException(Generated.NewErrorMessage()))));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.RawgEnriched);
        Assert.False(result.RawgAttempted);
    }

    [Fact]
    public async Task EnrichGameAsync_ReportsRawgAsAttempted_WhenItAnsweredAndGenuinelyHasNoSuchTitle()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(null));
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.RawgEnriched);
        Assert.True(result.RawgAttempted);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgRejectsTheKey_ThrowsEnrichmentAuthException()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        var handler = StubHttpMessageHandler.Returns(
            Json(HttpStatusCode.Unauthorized, NewProviderErrorBody()));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(handler));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        var authException = Assert.IsType<EnrichmentAuthException>(exception);
        Assert.Equal(EnrichmentProvider.Rawg, authException.Provider);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgReturns429_ThrowsEnrichmentRateLimitException()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        var handler = StubHttpMessageHandler.Returns(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(handler));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        var rateLimitException = Assert.IsType<EnrichmentRateLimitException>(exception);
        Assert.Equal(EnrichmentProvider.Rawg, rateLimitException.Provider);
        Assert.Equal(RateLimitBackoff.DefaultRetrySeconds, rateLimitException.RetryAfterSeconds);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheFirstRawgKeyIsRateLimited_SearchesAgainWithTheNextKey()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var firstKey = NewRawgApiKey();
        var secondKey = NewRawgApiKey();
        var handler = StubHttpMessageHandler.Sequence(
            new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            Json(HttpStatusCode.OK, JsonSerializer.Serialize(new RawgSearchResponse())));
        var (service, _) = NewService(new FakeDbDataSource(), rawgClient: NewRawgClient(handler));
        var credentials = RawgKeys(firstKey, secondKey);

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Null(exception);
        Assert.Contains(firstKey, handler.Requests[0].RequestUri?.Query, StringComparison.Ordinal);
        Assert.Contains(secondKey, handler.Requests[^1].RequestUri?.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheLastRawgKeyTriedIsRejected_ThrowsEnrichmentAuthException()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var handler = StubHttpMessageHandler.Sequence(
            new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            Json(HttpStatusCode.Unauthorized, NewProviderErrorBody()));
        var (service, _) = NewService(new FakeDbDataSource(), rawgClient: NewRawgClient(handler));
        var credentials = RawgKeys(NewRawgApiKey(), NewRawgApiKey());

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        var authException = Assert.IsType<EnrichmentAuthException>(exception);
        Assert.Equal(EnrichmentProvider.Rawg, authException.Provider);
    }

    [Fact]
    public async Task EnrichGameAsync_AfterAnEarlierGameRotatedPastTheFirstRawgKey_StartsTheNextGameOnTheSecondKey()
    {
        // Arrange
        var firstGameTitle = NewGameTitle();
        var secondGameTitle = NewGameTitle();
        var secondKey = NewRawgApiKey();
        var handler = StubHttpMessageHandler.Sequence(
            new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            Json(HttpStatusCode.OK, JsonSerializer.Serialize(new RawgSearchResponse())),
            Json(HttpStatusCode.OK, JsonSerializer.Serialize(new RawgSearchResponse())));
        var (service, _) = NewService(new FakeDbDataSource(), rawgClient: NewRawgClient(handler));
        var credentials = RawgKeys(NewRawgApiKey(), secondKey);
        await service.EnrichGameAsync(
            firstGameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Act
        await service.EnrichGameAsync(
            secondGameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains(secondKey, handler.Requests[^1].RequestUri?.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgsRetryAfterHeaderExceeds24Hours_ClampsToTheCap()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        var overshootSeconds = NewCount();
        var beyondTheCap = RateLimitBackoff.MaxRetrySeconds + overshootSeconds;
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.Add(
            HeaderNames.RetryAfter,
            beyondTheCap.ToString(CultureInfo.InvariantCulture));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Returns(response)));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        var rateLimitException = Assert.IsType<EnrichmentRateLimitException>(exception);
        Assert.Equal(RateLimitBackoff.MaxRetrySeconds, rateLimitException.RetryAfterSeconds);
    }

    [Fact]
    public async Task EnrichGameAsync_AfterThreeConsecutiveRawgTransportFailures_DisablesRawgAndRecordsItUnavailable()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        EnqueueEmptyCacheReads(dataSource, EnrichmentOrchestrationService.TransportFailureLimit);
        var handler = StubHttpMessageHandler.Throws(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(handler));

        // Act
        await EnrichRepeatedlyAsync(
            service, credentials, gameTitle, EnrichmentOrchestrationService.TransportFailureLimit);

        // Assert
        Assert.Contains(EnrichmentProvider.Rawg, service.TransportUnavailableProviders);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgIsDisabledMidBatch_SkipsRawgWithoutClearingTheStillConfiguredCredential()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));
        service.DisableProvider(EnrichmentProvider.Rawg);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(credentials.Rawg);
        Assert.False(result.RawgAttempted);
        Assert.False(result.RawgEnriched);
    }

    [Fact]
    public void RateLimitBackoffNext_DoublesThePreviousValue()
    {
        // Arrange
        var defaultRetryWholeSeconds = (int)RateLimitBackoff.DefaultRetrySeconds;
        var previous = Random.Shared.Next(defaultRetryWholeSeconds - 1) + 1;

        // Act
        var next = RateLimitBackoff.Next(previous);

        // Assert
        Assert.Equal(previous + previous, next);
    }

    [Fact]
    public void RateLimitBackoffNext_WhenDoublingWouldExceedTheCap_ClampsTo24Hours()
    {
        // Arrange
        var defaultRetryWholeSeconds = (int)RateLimitBackoff.DefaultRetrySeconds;
        var distanceBelowTheCap = Random.Shared.Next(defaultRetryWholeSeconds - 1) + 1;
        var previousThatDoublesPastTheCap = RateLimitBackoff.MaxRetrySeconds - distanceBelowTheCap;

        // Act
        var next = RateLimitBackoff.Next(previousThatDoublesPastTheCap);

        // Assert
        Assert.Equal(RateLimitBackoff.MaxRetrySeconds, next);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupHitsANetworkFailure_MarksTheTopupIncompleteInsteadOfFailingTheGame()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Null(exception);
        Assert.True(service.OpencriticTopupIncomplete);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupHitsANetworkFailure_ReportsTheGameAsNotOpenCriticEnriched()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.OpencriticEnriched);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupHitsANetworkFailure_DoesNotPersistThePartialGamesTheAdminSweepWould()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.DoesNotContain(
            dataSource.ExecutedCommands,
            command => command.ExecutedSql.Contains("INSERT INTO opencritic_cache", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupHitsANetworkFailure_DoesNotAdvanceTheSharedPaginationCursor()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.DoesNotContain(
            dataSource.ExecutedCommands,
            command => command.ExecutedSql.Contains("INSERT INTO opencritic_pagination_cursor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupHitsANetworkFailure_SkipsTheSecondTopupPlatform()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Throws(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupHitsAServerError_MarksTheTopupIncompleteInsteadOfThrowing()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Returns(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Null(exception);
        Assert.True(service.OpencriticTopupIncomplete);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupRejectsTheKey_ThrowsEnrichmentAuthException()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Returns(new HttpResponseMessage(HttpStatusCode.Forbidden));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        var authException = Assert.IsType<EnrichmentAuthException>(exception);
        Assert.Equal(EnrichmentProvider.OpenCritic, authException.Provider);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupIsRateLimited_ThrowsEnrichmentRateLimitExceptionWithTheDefaultBackoff()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Returns(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        var rateLimitException = Assert.IsType<EnrichmentRateLimitException>(exception);
        Assert.Equal(EnrichmentProvider.OpenCritic, rateLimitException.Provider);
        Assert.Equal(RateLimitBackoff.DefaultRetrySeconds, rateLimitException.RetryAfterSeconds);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheFirstOpenCriticKeyIsRejected_TopsUpBothPlatformsWithTheNextKey()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var secondKey = NewRapidApiKey();
        var handler = StubHttpMessageHandler.Sequence(
            new HttpResponseMessage(HttpStatusCode.Forbidden),
            Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray),
            Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray));
        var (service, _) = NewService(new FakeDbDataSource(), openCriticClient: NewOpenCriticClient(handler));
        var credentials = OpenCriticKeys(NewRapidApiKey(), secondKey);

        // Act
        var exception = await Record.ExceptionAsync(() => service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Null(exception);
        Assert.False(service.OpencriticTopupIncomplete);
        Assert.All(
            handler.Requests.ToArray()[1..],
            request => Assert.Equal(secondKey, Assert.Single(request.Headers.GetValues(OpenCriticClient.RapidApiKeyHeader))));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupPageIsNotExhausted_MarksTheTopupIncomplete()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Always(FullPageWithRequestsNearlyExhausted);
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(service.OpencriticTopupIncomplete);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheOpenCriticTopupExhaustsBothPlatforms_LeavesTheTopupMarkedComplete()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Always(() => Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));

        // Act
        await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(service.OpencriticTopupIncomplete);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCacheAlreadyMatchesTheTitle_NeverSpendsAnOpenCriticRequestOnATopup()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var topCriticScore = NewOpenCriticScore();
        var tier = NewOpenCriticTier();
        var percentRecommended = NewPercentRecommended();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(JsonSyntaxFixtureConstants.EmptyObject));
        dataSource.Enqueue(OpenCriticCacheRow(gameTitle, topCriticScore, tier, percentRecommended));
        var handler = StubHttpMessageHandler.Throws(NotCalled());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            openCriticClient: NewOpenCriticClient(handler));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(handler.Requests);
        Assert.Equal(topCriticScore, result.OcScore);
    }

    [Fact]
    public async Task EnrichGameAsync_AfterATopupHasAlreadyRunOnce_DoesNotAttemptASecondTopupForALaterGame()
    {
        // Arrange
        var firstGameTitle = NewGameTitle();
        var secondGameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Always(() => Json(HttpStatusCode.OK, JsonSyntaxFixtureConstants.EmptyArray));
        var (service, credentials) = NewService(dataSource, openCriticClient: NewOpenCriticClient(handler));
        await service.EnrichGameAsync(
            firstGameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);
        var requestsAfterFirstGame = handler.Requests.Count;

        // Act
        await service.EnrichGameAsync(
            secondGameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(requestsAfterFirstGame, handler.Requests.Count);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenNoOpenCriticClientIsConfigured_MatchesTheCacheWithoutAttemptingATopup()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var topCriticScore = NewOpenCriticScore();
        var tier = NewOpenCriticTier();
        var percentRecommended = NewPercentRecommended();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(JsonSyntaxFixtureConstants.EmptyObject));
        dataSource.Enqueue(OpenCriticCacheRow(gameTitle, topCriticScore, tier, percentRecommended));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(topCriticScore, result.OcScore);
        Assert.False(service.OpencriticTopupIncomplete);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenNoRawgClientIsConfigured_ReportsTheGameAsNotRawgEnrichedWithoutReadingTheCache()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var (service, credentials) = NewService(dataSource);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.RawgEnriched);
        Assert.DoesNotContain(
            dataSource.ExecutedCommands,
            command => command.ExecutedSql.Contains("FROM rawg_cache", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCachedRawgRowHasNoRawPayload_ReportsTheGameAsNotRawgEnriched()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(null));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.RawgEnriched);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgSearchMatchesNothing_CachesTheLookedAndFoundNothingResult()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var handler = StubHttpMessageHandler.Returns(Json(HttpStatusCode.OK, JsonSerializer.Serialize(new RawgSearchResponse())));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(handler));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.RawgEnriched);
        Assert.Contains(
            dataSource.ExecutedCommands,
            command => command.ExecutedSql.Contains("INSERT INTO rawg_cache", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenARawgServerErrorInterruptsAFailureStreak_ResetsTheConsecutiveTransportFailureCount()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var handler = ServerErrorOnAttempt(EnrichmentOrchestrationService.TransportFailureLimit);
        var attemptsEndingOneFailureShortOfASecondStreak =
            EnrichmentOrchestrationService.TransportFailureLimit + EnrichmentOrchestrationService.TransportFailureLimit - 1;
        var (service, credentials) = NewService(new FakeDbDataSource(), rawgClient: NewRawgClient(handler));

        // Act
        await EnrichRepeatedlyAsync(
            service, credentials, gameTitle, attemptsEndingOneFailureShortOfASecondStreak);

        // Assert
        Assert.Empty(service.TransportUnavailableProviders);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgMetacriticIsZero_LeavesTheCriticalScoreUnset()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Metacritic = ElementCountConstants.None })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result.CriticalScore);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgReportsAMetacriticScore_UsesItAsTheCriticalScore()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var metacriticScore = NewMetacriticScore();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Metacritic = metacriticScore })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(metacriticScore, result.CriticalScore);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheRawgDetailCallFailsAfterAMatch_KeepsTheSearchRowsScoreAndRatingAndLeavesRawgUnenriched()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var metacriticScore = NewMetacriticScore();
        var esrbRating = NewEsrbRatingName();
        var handler = StubHttpMessageHandler.Sequence(
            Json(HttpStatusCode.OK, SearchBody(MatchingSearchRow(gameTitle, metacriticScore, esrbRating))),
            new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var (service, credentials) = NewService(new FakeDbDataSource(), rawgClient: NewRawgClient(handler));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(metacriticScore, result.CriticalScore);
        Assert.Equal(esrbRating, result.Esrb);
        Assert.False(result.RawgEnriched);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheRawgDetailCallAnswersAfterAMatch_UsesTheDetailsScoreAndRatingOverTheSearchRows()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var detailScore = NewMetacriticScore();
        var detailRating = NewEsrbRatingName();
        var handler = StubHttpMessageHandler.Sequence(
            Json(HttpStatusCode.OK, SearchBody(MatchingSearchRow(gameTitle, NewMetacriticScore(), NewEsrbRatingName()))),
            Json(HttpStatusCode.OK, RawgDetail(new RawgGameDetail { Metacritic = detailScore, EsrbRating = new RawgNamed { Name = detailRating } })));
        var (service, credentials) = NewService(new FakeDbDataSource(), rawgClient: NewRawgClient(handler));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(detailScore, result.CriticalScore);
        Assert.Equal(detailRating, result.Esrb);
        Assert.True(result.RawgEnriched);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenOnlyRawgScores_ReportsTheScoreSourceAsRawgOnly()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var metacriticScore = NewMetacriticScore();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Metacritic = metacriticScore })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(EnrichmentOrchestrationService.RawgOnlyScoreSource, result.ScoreSource);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenOnlyOpenCriticScores_ReportsTheScoreSourceAsOcOnly()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var topCriticScore = NewOpenCriticScore();
        var tier = NewOpenCriticTier();
        var percentRecommended = NewPercentRecommended();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(JsonSyntaxFixtureConstants.EmptyObject));
        dataSource.Enqueue(OpenCriticCacheRow(gameTitle, topCriticScore, tier, percentRecommended));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(EnrichmentOrchestrationService.OpenCriticOnlyScoreSource, result.ScoreSource);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenBothProvidersScore_ReportsTheScoreSourceAsRawgPlusOc()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var metacriticScore = NewMetacriticScore();
        var topCriticScore = NewOpenCriticScore();
        var tier = NewOpenCriticTier();
        var percentRecommended = NewPercentRecommended();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Metacritic = metacriticScore })));
        dataSource.Enqueue(OpenCriticCacheRow(gameTitle, topCriticScore, tier, percentRecommended));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(EnrichmentOrchestrationService.RawgAndOpenCriticScoreSource, result.ScoreSource);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenNeitherProviderScores_LeavesTheScoreSourceUnset()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var (service, credentials) = NewService(new FakeDbDataSource());

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result.ScoreSource);
        Assert.Null(result.CriticalScore);
        Assert.Null(result.OcScore);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenAnOpenCriticMatchIsFound_CarriesItsTierAndPercentRecommended()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var topCriticScore = NewOpenCriticScore();
        var tier = NewOpenCriticTier();
        var percentRecommended = NewPercentRecommended();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(JsonSyntaxFixtureConstants.EmptyObject));
        dataSource.Enqueue(OpenCriticCacheRow(gameTitle, topCriticScore, tier, percentRecommended));
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.OpencriticEnriched);
        Assert.Equal(tier, result.OcTier);
        Assert.Equal(percentRecommended, result.OcPercentRecommended);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgReportsNoTags_LeavesMultiplayerUnknown()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(JsonSyntaxFixtureConstants.EmptyObject));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result.Multiplayer);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenARawgTagContainsAMultiplayerKeyword_ReportsTheGameAsMultiplayer()
    {
        // Arrange
        var nonMultiplayerTag = Generated.NewTagWithoutAMultiplayerKeyword();
        var multiplayerKeywordIndex = Random.Shared.Next(EnrichmentOrchestrationService.MultiplayerKeywords.Length);
        var multiplayerKeyword = EnrichmentOrchestrationService.MultiplayerKeywords[multiplayerKeywordIndex];
        var multiplayerKeywordTag = $"{Generated.NewTagWithoutAMultiplayerKeyword()} {multiplayerKeyword.ToUpperInvariant()}";
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Tags = Named(nonMultiplayerTag, multiplayerKeywordTag) })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Multiplayer);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgHasTagsButNoneAreMultiplayer_ReportsTheGameAsSingleplayer()
    {
        // Arrange
        var nonMultiplayerTag = Generated.NewTagWithoutAMultiplayerKeyword();
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Tags = Named(nonMultiplayerTag) })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.Multiplayer);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnHasNoGenres_FallsBackToRawgGenres()
    {
        // Arrange
        var primaryGenreName = NewGenre();
        var secondaryGenreName = NewGenre();
        var primaryGenrePriority = NewGenrePriorityRank();
        var genrePriorityGap = NewPositiveRankGap();
        var secondaryGenrePriority = primaryGenrePriority + genrePriorityGap;
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Genres = Named(secondaryGenreName, primaryGenreName) })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { Genres = [] }));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));
        var priorities = Priorities(
            (primaryGenreName.ToLowerInvariant(), primaryGenrePriority),
            (secondaryGenreName.ToLowerInvariant(), secondaryGenrePriority));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, priorities, NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(primaryGenreName, result.Genre);
        Assert.Equal(secondaryGenreName, result.Subgenre);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTitleIdIsNull_SkipsThePsnCatalogLookupEntirely()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        var catalogClient = new FakeCatalogClient(NotCalled());
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ElementCountConstants.None, catalogClient.CallCount);
        Assert.Null(result.PsnRating);
        Assert.False(result.PsnEnriched);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnResolvesAConceptCarryingNoStarRating_StillReportsPsnEnriched()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        var (service, credentials) = NewService(
            dataSource,
            catalogClient: new FakeCatalogClient(new TitleConcept { ConceptId = NewConceptId() }));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.PsnEnriched);
        Assert.Null(result.PsnRating);
        Assert.Null(result.Genre);
        Assert.Null(result.Publisher);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCachedPsnConceptIsReused_ReportsPsnEnrichedWithoutCallingTheCatalogClient()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { ConceptFetchedAt = DateTimeOffset.UtcNow }));
        var catalogClient = new FakeCatalogClient(NotCalled());
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.PsnEnriched);
        Assert.Equal(ElementCountConstants.None, catalogClient.CallCount);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnAnswersWithAConceptCarryingNoConceptId_LeavesPsnEnrichedFalse()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        var catalogClient = new FakeCatalogClient(new TitleConcept());
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.False(
            result.PsnEnriched,
            "a concept object with no concept id is PS Store answering with nothing, not a resolution.");
        Assert.DoesNotContain(
            dataSource.ExecutedCommands,
            command => command.ExecutedSql.Contains("INSERT INTO psn_catalog_cache", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCachedPsnRowResolvedNoConceptId_AsksTheCatalogClientAgainRatherThanServingIt()
    {
        // Arrange
        var freshStarRating = NewStarRating();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache
        {
            ConceptFetchedAt = DateTimeOffset.UtcNow,
            IncludeConceptId = false,
        }));
        dataSource.Enqueue(FakeDbCommand.ThatAffectsOneRow());
        dataSource.Enqueue(EmptyReader());
        var catalogClient = new FakeCatalogClient(new TitleConcept { ConceptId = NewConceptId(), StarRating = freshStarRating });
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ElementCountConstants.Single, catalogClient.CallCount);
        Assert.Equal(freshStarRating, result.PsnRating);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCachedPsnRowResolvedNoConceptIdAndPsnStillPublishesNone_LeavesPsnEnrichedFalseSoTheTitleIsRetried()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache
        {
            ConceptFetchedAt = DateTimeOffset.UtcNow,
            IncludeConceptId = false,
        }));
        var catalogClient = new FakeCatalogClient(new TitleConcept());
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ElementCountConstants.Single, catalogClient.CallCount);
        Assert.False(
            result.PsnEnriched,
            "psn_enriched is the retry gate, so a cached row that resolved nothing must not flip it.");
    }

    [Fact]
    public async Task EnrichGameAsync_WhenPsnIsSkippedBecauseItAlreadySucceeded_StillReconcilesFromItsCachedConcept()
    {
        // Arrange
        var psnGenreName = NewGenre();
        var psnPublisherName = NewPublisher();
        var psnEsrbRating = NewContentRating();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail
        {
            Genres = Named(NewGenre()),
            Publishers = Named(NewPublisher()),
            EsrbRating = new RawgNamed { Name = NewContentRating() },
        })));
        dataSource.Enqueue(PsnCatalogCacheRow(
            new PsnCatalogCache { Genres = [psnGenreName], RatingAuthority = EnrichmentOrchestrationService.EsrbAuthority },
            publisher: psnPublisherName,
            contentRating: psnEsrbRating));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(
            dataSource,
            rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle,
            titleId,
            EmptyPriorities(),
            NoTierRules,
            credentials,
            OnlyRawgNeeded(),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(psnGenreName, result.Genre);
        Assert.Equal(psnPublisherName, result.Publisher);
        Assert.Equal(psnEsrbRating, result.Esrb);
        Assert.False(
            result.PsnEnriched,
            "the pass never asked PS Store, so it must not claim a resolution that would open the psn_rating guard.");
        Assert.False(result.PsnAttempted);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenRawgIsSkippedBecauseItAlreadySucceeded_StillReconcilesFromItsCachedDetail()
    {
        // Arrange
        var rawgPublisherName = NewPublisher();
        var rawgDeveloperName = NewPublisher();
        var metacriticScore = NewMetacriticScore();
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail
        {
            Publishers = Named(rawgPublisherName),
            Developers = Named(rawgDeveloperName),
            Metacritic = metacriticScore,
        })));
        dataSource.Enqueue(PsnCatalogCacheRow(new PsnCatalogCache { StarRating = NewStarRating() }));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, catalogClient: new FakeCatalogClient(NotCalled()));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle,
            titleId,
            EmptyPriorities(),
            NoTierRules,
            credentials,
            OnlyPsnNeeded(),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(rawgPublisherName, result.Publisher);
        Assert.Equal(rawgDeveloperName, result.Developer);
        Assert.Equal(metacriticScore, result.CriticalScore);
        Assert.True(result.PsnEnriched);
        Assert.False(
            result.RawgEnriched,
            "the pass never asked RAWG, so it must not claim a resolution that would open the developer guard.");
        Assert.False(result.RawgAttempted);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenOpenCriticIsSkippedBecauseItAlreadySucceeded_StillReportsBothScoreSources()
    {
        // Arrange
        var metacriticScore = NewMetacriticScore();
        var topCriticScore = NewOpenCriticScore();
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Metacritic = metacriticScore })));
        dataSource.Enqueue(OpenCriticCacheRow(
            gameTitle, topCriticScore, NewOpenCriticTier(), NewPercentRecommended()));
        var (service, credentials) = NewService(
            dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle,
            null,
            EmptyPriorities(),
            NoTierRules,
            credentials,
            OnlyRawgNeeded(),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(EnrichmentOrchestrationService.RawgAndOpenCriticScoreSource, result.ScoreSource);
        Assert.Equal(topCriticScore, result.OcScore);
        Assert.False(
            result.OpencriticEnriched,
            "the pass never asked OpenCritic, so it must not claim a resolution that would open the oc_score guard.");
        Assert.False(result.OpencriticAttempted);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCatalogClientHitsATransportFailure_ResolvesEmptyPsnSignalsInsteadOfThrowing()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        var catalogClient = new FakeCatalogClient(new HttpRequestException(NewErrorMessage()));
        var (service, credentials) = NewService(dataSource, catalogClient: catalogClient);

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result.PsnRating);
        Assert.Null(result.Genre);
        Assert.False(result.PsnEnriched);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenTheCatalogClientHitsATransportFailure_DoesNotWriteAPsnCatalogCacheRow()
    {
        // Arrange
        var gameTitle = NewGameTitle();
        var titleId = Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix);
        var dataSource = new FakeDbDataSource();
        var (service, credentials) = NewService(dataSource, catalogClient: new FakeCatalogClient(new HttpRequestException(NewErrorMessage())));

        // Act
        await service.EnrichGameAsync(
            gameTitle, titleId, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.DoesNotContain(
            dataSource.ExecutedCommands,
            command => command.ExecutedSql.Contains("INSERT INTO psn_catalog_cache", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnrichGameAsync_WhenThePublisherMatchesAnAaaRule_ClassifiesTheTierAsAaa()
    {
        // Arrange
        var aaaPublisherName = NewPublisher();
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(new RawgGameDetail { Publishers = Named(aaaPublisherName) })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), PublisherTierRuleSet.Prepare([AaaPublisherRule(aaaPublisherName)]), credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PublisherTierRuleSet.AaaTier, result.AaaTier);
    }

    [Fact]
    public async Task EnrichGameAsync_WhenOnlyTheDeveloperMatchesAnAaaRule_ClassifiesTheTierFromTheDeveloper()
    {
        // Arrange
        var aaaDeveloperName = NewPublisher();
        var gameTitle = NewGameTitle();
        var dataSource = new FakeDbDataSource();
        dataSource.Enqueue(RawgCacheRow(RawgDetail(
            new RawgGameDetail { Developers = Named(aaaDeveloperName), Publishers = [] })));
        dataSource.Enqueue(EmptyReader());
        var (service, credentials) = NewService(dataSource, rawgClient: NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())));

        // Act
        var result = await service.EnrichGameAsync(
            gameTitle, null, EmptyPriorities(), PublisherTierRuleSet.Prepare([AaaPublisherRule(aaaDeveloperName)]), credentials, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PublisherTierRuleSet.AaaTier, result.AaaTier);
    }

    private static Dictionary<string, int> EmptyPriorities() =>
        new Dictionary<string, int>(StringComparer.Ordinal);

    private static EnrichmentNeed OnlyRawgNeeded() =>
        new(NewGameId(), Rawg: true, OpenCritic: false, Psn: false);

    private static EnrichmentNeed OnlyPsnNeeded() =>
        new(NewGameId(), Rawg: false, OpenCritic: false, Psn: true);

    private static Dictionary<string, int> Priorities(params (string Name, int Priority)[] entries) =>
        entries.ToDictionary(entry => entry.Name, entry => entry.Priority, StringComparer.Ordinal);

    private static PublisherTierRule AaaPublisherRule(string publisherOrDeveloperName) =>
        new(NewPublisherTierRuleId(), publisherOrDeveloperName.ToLowerInvariant(), PublisherTierRuleSet.AaaTier, PublisherTierRuleSet.ExactMatchKind);

    private static (EnrichmentOrchestrationService Service, EnrichmentCredentials Credentials) NewService(
        FakeDbDataSource dataSource,
        IRawgClient? rawgClient = null,
        IOpenCriticClient? openCriticClient = null,
        ICatalogClient? catalogClient = null)
    {
        var service = new EnrichmentOrchestrationService(
            rawgClient ?? NewRawgClient(StubHttpMessageHandler.Throws(NotCalled())),
            openCriticClient ?? NewOpenCriticClient(StubHttpMessageHandler.Throws(NotCalled())),
            catalogClient ?? new FakeCatalogClient(NotCalled()),
            new EnrichmentRepository(dataSource),
            new OpenCriticCacheRepository(dataSource));
        return (service, Credentials(rawgClient, openCriticClient, catalogClient));
    }

    private static EnrichmentCredentials Credentials(
        IRawgClient? rawgClient,
        IOpenCriticClient? openCriticClient,
        ICatalogClient? catalogClient)
    {
        var rawgApiKey = Guid.NewGuid().ToString();
        var openCriticApiKey = Guid.NewGuid().ToString();
        return new()
        {
            Rawg = rawgClient is null ? [] : [new RawgCredential { ApiKey = rawgApiKey }],
            OpenCritic = openCriticClient is null ? [] : [new OpenCriticCredential { RapidApiKey = openCriticApiKey }],
            Psn = new PsnSessionRotation(
                catalogClient is null ? [] : [new PsnSession(null, null, NullPsnRateLimiter.Unthrottled)],
                TelemetryHarness.Shared.Telemetry),
        };
    }

    private static EnrichmentCredentials RawgKeys(params string[] apiKeys) => new()
    {
        Rawg = [.. apiKeys.Select(apiKey => new RawgCredential { ApiKey = apiKey })],
        Psn = new PsnSessionRotation([], TelemetryHarness.Shared.Telemetry),
    };

    private static EnrichmentCredentials OpenCriticKeys(params string[] rapidApiKeys) => new()
    {
        OpenCritic = [.. rapidApiKeys.Select(rapidApiKey => new OpenCriticCredential { RapidApiKey = rapidApiKey })],
        Psn = new PsnSessionRotation([], TelemetryHarness.Shared.Telemetry),
    };

    private static RawgClient NewRawgClient(StubHttpMessageHandler handler) =>
        new(new HttpClient(handler), NewProviderBaseAddressUnderAPathPrefix());

    private static OpenCriticClient NewOpenCriticClient(StubHttpMessageHandler handler) =>
        new(new HttpClient(handler), NewProviderBaseAddress(), NullOpenCriticRateLimiter.Unthrottled);

    private static InvalidOperationException NotCalled() => new("This collaborator must not be called.");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        JsonResponse.WithStatus(status, body);

    private static FakeDbCommand EmptyReader() => FakeDbCommand.WithReader(new DataTable());

    private static void EnqueueEmptyCacheReads(FakeDbDataSource dataSource, int enrichmentAttempts)
    {
        for (var attempt = 0; attempt < enrichmentAttempts; attempt++)
        {
            dataSource.Enqueue(EmptyReader());
            dataSource.Enqueue(EmptyReader());
        }
    }

    private static StubHttpMessageHandler ServerErrorOnAttempt(int serverErrorAttempt)
    {
        var attempts = ElementCountConstants.None;
        return StubHttpMessageHandler.Responds(() =>
        {
            attempts++;
            return attempts == serverErrorAttempt
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
                : Task.FromException<HttpResponseMessage>(new HttpRequestException(NewErrorMessage()));
        });
    }

    private static async Task EnrichRepeatedlyAsync(
        EnrichmentOrchestrationService service, EnrichmentCredentials credentials, string title, int enrichmentAttempts)
    {
        for (var attempt = 0; attempt < enrichmentAttempts; attempt++)
        {
            await service.EnrichGameAsync(
                title, null, EmptyPriorities(), NoTierRules, credentials, cancellationToken: TestContext.Current.CancellationToken);
        }
    }

    private static HttpResponseMessage FullPageWithRequestsNearlyExhausted()
    {
        var entries = Enumerable
            .Range(1, OpenCriticClient.DefaultPageSize)
            .Select(id => JsonSerializer.Serialize(new OpenCriticGameEntry
            {
                Id = id,
                Name = NewGameTitle(),
                TopCriticScore = NewOpenCriticScore(),
                Tier = NewOpenCriticTier(),
            }));
        var remainingRequestsBelowTheFloor = Random.Shared.Next(OpenCriticClient.MinimumRemainingRequests);
        var response = Json(HttpStatusCode.OK, $"[{string.Join(',', entries)}]");
        response.Headers.Add(
            OpenCriticClient.RemainingRequestsHeader, remainingRequestsBelowTheFloor.ToString(CultureInfo.InvariantCulture));
        return response;
    }

    private static string RawgDetail(RawgGameDetail detail) =>
        JsonSerializer.Serialize(detail, RawgWireFormat);

    private static string SearchBody(params RawgSearchResult[] results) =>
        JsonSerializer.Serialize(new RawgSearchResponse { Results = results }, RawgWireFormat);

    private static RawgSearchResult MatchingSearchRow(string gameTitle, double metacriticScore, string esrbRating) => new()
    {
        Id = NewRawgGameId(),
        Name = gameTitle,
        Metacritic = metacriticScore,
        EsrbRating = new RawgNamed { Name = esrbRating },
        Platforms = [new RawgSearchPlatformEntry { Platform = new RawgSearchPlatform { Id = RawgMatcher.Ps4PlatformId, Name = NewRawgPlatformName() } }],
    };

    private static RawgNamed[] Named(params string[] names) =>
        [.. names.Select(name => new RawgNamed { Name = name })];

    private static FakeDbCommand RawgCacheRow(string? raw)
    {
        var table = FakeResultSet.WithColumns(
            typeof(string),
            typeof(int),
            typeof(string));
        table.Rows.Add(NewGameTitle(), NewRawgGameId(), raw is null ? DBNull.Value : raw);
        return FakeDbCommand.WithReader(table);
    }

    private static FakeDbCommand OpenCriticCacheRow(string name, double topCriticScore, string tier, double percentRecommended)
    {
        var table = FakeResultSet.WithColumns(
            typeof(int),
            typeof(string),
            typeof(double),
            typeof(string),
            typeof(double));
        table.Rows.Add(NewOpenCriticGameId(), name, topCriticScore, tier, percentRecommended);
        return FakeDbCommand.WithReader(table);
    }

    private static FakeDbCommand PsnCatalogCacheRow(PsnCatalogCache cache, string? publisher = null, string? contentRating = null)
    {
        var table = FakeResultSet.WithColumns(
            typeof(string),
            typeof(string),
            typeof(object),
            typeof(double),
            typeof(string),
            typeof(DateOnly),
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(bool),
            typeof(DateTimeOffset),
            typeof(string));
        var resolvedAt = cache.IncludeConceptFetchedAt
            ? cache.ConceptFetchedAt ?? DateTimeOffset.UtcNow
            : (DateTimeOffset?)null;
        table.Rows.Add(
            Generated.NewTitleId(TitlePlatform.Ps4TitleIdPrefix),
            cache.IncludeConceptId ? NewConceptId() : DBNull.Value,
            cache.Genres.ToArray(),
            cache.StarRating is null ? DBNull.Value : cache.StarRating,
            publisher is null ? DBNull.Value : publisher,
            cache.ReleaseDate is null ? DBNull.Value : cache.ReleaseDate,
            Generated.NewCoverImageAddress(),
            contentRating is null ? DBNull.Value : contentRating,
            cache.RatingAuthority is null ? DBNull.Value : cache.RatingAuthority,
            cache.Multiplayer is null ? DBNull.Value : cache.Multiplayer,
            resolvedAt is null ? DBNull.Value : resolvedAt,
            DBNull.Value);
        return FakeDbCommand.WithReader(table);
    }

    private sealed record PsnCatalogCache
    {
        public IReadOnlyList<string> Genres { get; init; } = [];

        public string? RatingAuthority { get; init; }

        public bool? Multiplayer { get; init; }

        public DateOnly? ReleaseDate { get; init; }

        public double? StarRating { get; init; }

        public DateTimeOffset? ConceptFetchedAt { get; init; }

        public bool IncludeConceptFetchedAt { get; init; } = true;

        public bool IncludeConceptId { get; init; } = true;
    }

    private sealed class FakeCatalogClient : ICatalogClient
    {
        private readonly Func<Task<TitleConcept>> _invoke;

        public FakeCatalogClient(TitleConcept result) => _invoke = () => Task.FromResult(result);

        public FakeCatalogClient(Exception toThrow) => _invoke = () => Task.FromException<TitleConcept>(toThrow);

        public int CallCount { get; private set; }

        public Task<TitleConcept> TitleConceptAsync(
            PsnSession session,
            string titleId,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return _invoke();
        }
    }
}
