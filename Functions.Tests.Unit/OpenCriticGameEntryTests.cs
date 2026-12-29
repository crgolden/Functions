namespace Functions.Tests.Unit;

using System.Text.Json;
using Functions.Curator.OpenCritic;
using static Functions.Tests.Unit.OpenCriticGameEntryFixtureConstants;

[Trait("Category", "Unit")]
public sealed class OpenCriticGameEntryTests
{
    private const double NoDataScore = -1;
    private const double LowestScore = 0;

    [Fact]
    public void ToGame_TreatsANegativePercentRecommendedAsNoData_NotAsAPercentage()
    {
        // Arrange
        var topCriticScore = Generated.NewCriticScore();
        var body = UnrecommendedEntryBody(topCriticScore);
        var entry = JsonSerializer.Deserialize<OpenCriticGameEntry>(body);

        // Act
        var game = entry?.ToGame(body);

        // Assert
        Assert.NotNull(game);
        Assert.Null(game.PercentRecommended);
        Assert.Equal(topCriticScore, game.TopCriticScore);
    }

    [Fact]
    public void ToGame_TreatsANegativeTopCriticScoreAsNoData()
    {
        // Arrange
        var percentRecommended = Generated.NewPercentRecommended();
        var entry = new OpenCriticGameEntry
        {
            Id = Generated.NewOpenCriticGameId(),
            Name = Generated.NewGameTitle(),
            TopCriticScore = NoDataScore,
            PercentRecommended = percentRecommended,
        };

        // Act
        var game = entry.ToGame(Generated.NewOpenCriticRawPayload());

        // Assert
        Assert.NotNull(game);
        Assert.Null(game.TopCriticScore);
        Assert.Equal(percentRecommended, game.PercentRecommended);
    }

    [Fact]
    public void ToGame_KeepsAGenuineZero_BecauseZeroIsAScoreAndMinusOneIsAbsence()
    {
        // Arrange
        var entry = new OpenCriticGameEntry
        {
            Id = Generated.NewOpenCriticGameId(),
            Name = Generated.NewGameTitle(),
            TopCriticScore = LowestScore,
            PercentRecommended = LowestScore,
        };

        // Act
        var game = entry.ToGame(Generated.NewOpenCriticRawPayload());

        // Assert
        Assert.NotNull(game);
        Assert.Equal(LowestScore, game.TopCriticScore);
        Assert.Equal(LowestScore, game.PercentRecommended);
    }

    [Fact]
    public void ToGame_ReturnsNull_WhenTheEntryHasNoUsableIdentity()
    {
        // Arrange
        OpenCriticGameEntry[] entriesWithNoUsableIdentity =
        [
            new() { Id = null, Name = Generated.NewGameTitle() },
            new() { Id = Generated.NewOpenCriticGameId(), Name = null },
            new() { Id = Generated.NewOpenCriticGameId(), Name = Generated.NewBlank() },
        ];

        // Act
        var games = entriesWithNoUsableIdentity.Select(entry => entry.ToGame(Generated.NewOpenCriticRawPayload()));

        // Assert
        Assert.Equal([null, null, null], games);
    }

    [Fact]
    public void Deserialize_PreservesUnmappedFields_SoNothingIsLostFromTheStoredRawPayload()
    {
        // Arrange
        var body = UnrecommendedEntryBody(Generated.NewCriticScore());

        // Act
        var entry = JsonSerializer.Deserialize<OpenCriticGameEntry>(body);

        // Assert
        Assert.NotNull(entry);
        Assert.Contains(ReviewCountPropertyName, entry.AdditionalFields.Keys);
        Assert.Contains(FirstReleaseDatePropertyName, entry.AdditionalFields.Keys);
    }

    private static string UnrecommendedEntryBody(double topCriticScore) => JsonSerializer.Serialize(new
    {
        percentRecommended = NoDataScore,
        numReviews = Generated.NewPsnRatingCount(),
        topCriticScore,
        tier = Generated.NewOpenCriticTier(),
        name = Generated.NewGameTitle(),
        id = Generated.NewOpenCriticGameId(),
        firstReleaseDate = Generated.NewReleaseTimestamp(),
    });
}
