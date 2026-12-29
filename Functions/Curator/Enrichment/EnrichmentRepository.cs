namespace Functions.Curator.Enrichment;

using System.Data.Common;
using Functions.Curator.Catalog;
using Functions.Curator.OpenCritic;
using Functions.Curator.Rawg;
using Functions.Curator.Store;
using Functions.Extensions;

public sealed class EnrichmentRepository
{
    internal const string CatalogEnrichmentPassLockKey = "catalog_enrichment_pass";
    internal const string StoreProductPassLockKey = "store_product_enrichment";

    private const string SaveGameEnrichmentSql = $"""
        INSERT INTO {GameEnrichmentColumns.Table} (
            game_id, {GameEnrichmentColumns.GenreId}, {GameEnrichmentColumns.SubgenreId}, {GameEnrichmentColumns.ReleaseYear}, {GameEnrichmentColumns.Developer}, {GameEnrichmentColumns.Publisher}, {GameEnrichmentColumns.Esrb}, {GameEnrichmentColumns.Multiplayer},
            {GameEnrichmentColumns.CriticalScore}, oc_score, oc_tier, oc_percent_recommended, psn_rating, psn_rating_count,
            {GameEnrichmentColumns.ScoreSource}, {GameEnrichmentColumns.AaaTier}, rawg_enriched, opencritic_enriched, psn_enriched, rawg_attempted_at,
            opencritic_attempted_at, psn_attempted_at
        )
        VALUES (@game_id, @genre_id, @subgenre_id, @release_year, @developer, @publisher, @esrb,
                @multiplayer, @critical_score, @oc_score, @oc_tier, @oc_percent_recommended,
                @psn_rating, @psn_rating_count, @score_source, @aaa_tier, @rawg_enriched,
                @opencritic_enriched, @psn_enriched, CASE WHEN @rawg_attempted THEN now() END,
                CASE WHEN @opencritic_attempted THEN now() END,
                CASE WHEN @psn_attempted THEN now() END)
        ON CONFLICT (game_id) DO UPDATE SET
            {GameEnrichmentColumns.GenreId} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.GenreId}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.GenreId}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.GenreId})
            END,
            {GameEnrichmentColumns.SubgenreId} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.SubgenreId}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.SubgenreId}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.SubgenreId})
            END,
            {GameEnrichmentColumns.ReleaseYear} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.ReleaseYear}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.ReleaseYear}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.ReleaseYear})
            END,
            {GameEnrichmentColumns.Developer} = CASE
                WHEN @rawg_enriched THEN EXCLUDED.{GameEnrichmentColumns.Developer}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.Developer}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.Developer})
            END,
            {GameEnrichmentColumns.Publisher} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.Publisher}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.Publisher}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.Publisher})
            END,
            {GameEnrichmentColumns.Esrb} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.Esrb}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.Esrb}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.Esrb})
            END,
            {GameEnrichmentColumns.Multiplayer} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.Multiplayer}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.Multiplayer}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.Multiplayer})
            END,
            {GameEnrichmentColumns.CriticalScore} = CASE
                WHEN @rawg_enriched THEN EXCLUDED.{GameEnrichmentColumns.CriticalScore}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.CriticalScore}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.CriticalScore})
            END,
            oc_score = CASE
                WHEN @opencritic_enriched THEN EXCLUDED.oc_score
                ELSE COALESCE(EXCLUDED.oc_score, {GameEnrichmentColumns.Table}.oc_score)
            END,
            oc_tier = CASE
                WHEN @opencritic_enriched THEN EXCLUDED.oc_tier
                ELSE COALESCE(EXCLUDED.oc_tier, {GameEnrichmentColumns.Table}.oc_tier)
            END,
            oc_percent_recommended = CASE
                WHEN @opencritic_enriched THEN EXCLUDED.oc_percent_recommended
                ELSE COALESCE(EXCLUDED.oc_percent_recommended, {GameEnrichmentColumns.Table}.oc_percent_recommended)
            END,
            psn_rating = CASE
                WHEN @psn_enriched THEN EXCLUDED.psn_rating
                ELSE COALESCE(EXCLUDED.psn_rating, {GameEnrichmentColumns.Table}.psn_rating)
            END,
            psn_rating_count = CASE
                WHEN @psn_enriched THEN EXCLUDED.psn_rating_count
                ELSE COALESCE(EXCLUDED.psn_rating_count, {GameEnrichmentColumns.Table}.psn_rating_count)
            END,
            {GameEnrichmentColumns.ScoreSource} = CASE
                WHEN @rawg_enriched THEN EXCLUDED.{GameEnrichmentColumns.ScoreSource}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.ScoreSource}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.ScoreSource})
            END,
            {GameEnrichmentColumns.AaaTier} = CASE
                WHEN @rawg_enriched OR @psn_enriched THEN EXCLUDED.{GameEnrichmentColumns.AaaTier}
                ELSE COALESCE(EXCLUDED.{GameEnrichmentColumns.AaaTier}, {GameEnrichmentColumns.Table}.{GameEnrichmentColumns.AaaTier})
            END,
            rawg_enriched = {GameEnrichmentColumns.Table}.rawg_enriched OR EXCLUDED.rawg_enriched,
            opencritic_enriched = {GameEnrichmentColumns.Table}.opencritic_enriched OR EXCLUDED.opencritic_enriched,
            psn_enriched = {GameEnrichmentColumns.Table}.psn_enriched OR EXCLUDED.psn_enriched,
            rawg_attempted_at = CASE
                WHEN @rawg_attempted THEN now()
                ELSE {GameEnrichmentColumns.Table}.rawg_attempted_at
            END,
            opencritic_attempted_at = CASE
                WHEN @opencritic_attempted THEN now()
                ELSE {GameEnrichmentColumns.Table}.opencritic_attempted_at
            END,
            psn_attempted_at = CASE
                WHEN @psn_attempted THEN now()
                ELSE {GameEnrichmentColumns.Table}.psn_attempted_at
            END,
            enriched_at = now()
        """;

    private const string GetStoreProductsSql = """
        SELECT g.game_id, g.canonical_title, c.title_id, c.store_product_id
        FROM games g
        JOIN psn_catalog_cache c ON c.game_id = g.game_id
        LEFT JOIN game_enrichment ge ON ge.game_id = g.game_id
        WHERE c.store_product_id IS NOT NULL
          AND COALESCE(ge.psn_enriched, false) = false
        ORDER BY ge.psn_attempted_at NULLS FIRST, g.game_id
        LIMIT @limit
        """;

    private const string GetGenresWithLabelsSql = "SELECT genre_id, name, display_name, priority FROM genres WHERE active = true";
    private const string GetOpenCriticGamesSql = "SELECT oc_game_id, name, top_critic_score, tier, percent_recommended FROM opencritic_cache";
    private const string GetRawgCacheSql = "SELECT normalized_title, rawg_game_id, raw FROM rawg_cache WHERE normalized_title = @normalized_title";

    private const string SaveRawgCacheSql = """
        INSERT INTO rawg_cache (normalized_title, rawg_game_id, raw)
        VALUES (@normalized_title, @rawg_game_id, @raw::jsonb)
        ON CONFLICT (normalized_title) DO UPDATE SET
            rawg_game_id = EXCLUDED.rawg_game_id,
            raw = EXCLUDED.raw,
            fetched_at = now()
        """;

    private const string GetPsnCatalogCacheSql = """
        SELECT title_id, concept_id, genres, star_rating, publisher, release_date, cover_image_url,
               content_rating, rating_authority, multiplayer, concept_fetched_at, concept_type
        FROM psn_catalog_cache WHERE title_id = @title_id
        """;

    private const string SavePsnCatalogCacheSql = """
        INSERT INTO psn_catalog_cache (title_id, concept_id, genres, star_rating, publisher,
                                        release_date, cover_image_url, content_rating,
                                        rating_authority, multiplayer, concept_fetched_at, concept_type)
        VALUES (@title_id, @concept_id, @genres, @star_rating, @publisher, @release_date::date,
                @cover_image_url, @content_rating, @rating_authority, @multiplayer, now(), @concept_type)
        ON CONFLICT (title_id) DO UPDATE SET
            concept_id = EXCLUDED.concept_id,
            genres = EXCLUDED.genres,
            star_rating = EXCLUDED.star_rating,
            publisher = EXCLUDED.publisher,
            release_date = EXCLUDED.release_date,
            cover_image_url = COALESCE(EXCLUDED.cover_image_url, psn_catalog_cache.cover_image_url),
            content_rating = EXCLUDED.content_rating,
            rating_authority = EXCLUDED.rating_authority,
            multiplayer = EXCLUDED.multiplayer,
            concept_fetched_at = now(),
            concept_type = EXCLUDED.concept_type,
            fetched_at = now()
        """;

    private const string ClassifyMediaAppSql = """
        UPDATE games SET content_kind = @content_kind, updated_at = now()
        WHERE game_id IN (SELECT game_id FROM game_concepts WHERE concept_id = @concept_id)
          AND content_kind IS DISTINCT FROM @content_kind
        """;

    private const string GetEnrichmentNeedsSql = """
        SELECT candidate.game_id,
               game_enrichment.game_id IS NULL OR NOT game_enrichment.rawg_enriched,
               game_enrichment.game_id IS NULL OR NOT game_enrichment.opencritic_enriched,
               game_enrichment.game_id IS NULL OR NOT game_enrichment.psn_enriched
        FROM unnest(@game_ids::uuid[]) AS candidate(game_id)
        LEFT JOIN game_enrichment ON game_enrichment.game_id = candidate.game_id
        WHERE game_enrichment.game_id IS NULL
           OR NOT game_enrichment.rawg_enriched
           OR NOT game_enrichment.opencritic_enriched
           OR NOT game_enrichment.psn_enriched
        """;

    private const string GetActiveGenresSql = "SELECT genre_id, name, priority FROM genres WHERE active = true";
    private const string ListPublisherTierRulesSql = "SELECT tier_id, pattern, tier, match_kind FROM publisher_tiers";
    private const string GetFingerprintSql = "SELECT rules_fingerprint FROM curation_rule_pass_state WHERE pass_name = @pass_name";

    private const string SetFingerprintSql = """
        INSERT INTO curation_rule_pass_state (pass_name, rules_fingerprint)
        VALUES (@pass_name, @fingerprint)
        ON CONFLICT (pass_name) DO UPDATE SET
            rules_fingerprint = EXCLUDED.rules_fingerprint, last_ran_at = now()
        """;

    private const string ListGameTiersSql = """
        SELECT game_id, publisher, developer, aaa_tier FROM game_enrichment
        WHERE publisher IS NOT NULL OR developer IS NOT NULL
        """;

    private const string UpdateGameTiersSql = """
        UPDATE game_enrichment SET aaa_tier = changed.aaa_tier
        FROM unnest(@game_ids, @aaa_tiers) AS changed (game_id, aaa_tier)
        WHERE game_enrichment.game_id = changed.game_id
        """;

    private readonly DbDataSource _dataSource;

    public EnrichmentRepository(DbDataSource dataSource) => _dataSource = dataSource;

    public Task<AdvisoryLockHandle> TryLockCatalogEnrichmentPassAsync(CancellationToken cancellationToken = default) =>
        AdvisoryLockHandle.TryAcquireAsync(
            _dataSource, CuratorAdvisoryLocks.EnrichmentRun, CatalogEnrichmentPassLockKey, cancellationToken);

    public Task<AdvisoryLockHandle> TryLockStoreProductPassAsync(CancellationToken cancellationToken = default) =>
        AdvisoryLockHandle.TryAcquireAsync(
            _dataSource, CuratorAdvisoryLocks.EnrichmentRun, StoreProductPassLockKey, cancellationToken);

    public async Task<List<StoreProductCandidate>> GetStoreProductsNeedingPsnEnrichmentAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetStoreProductsSql;
        cmd.AddParam(CuratorSqlParameters.Limit, limit);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var candidates = new List<StoreProductCandidate>();
        while (await reader.ReadAsync(cancellationToken))
        {
            candidates.Add(new StoreProductCandidate(
                reader.GetGuid(StoreProductColumns.GameId),
                reader.GetString(StoreProductColumns.CanonicalTitle),
                reader.GetString(StoreProductColumns.TitleId),
                reader.GetString(StoreProductColumns.StoreProductId)));
        }

        return candidates;
    }

    public async Task<List<StoreGenre>> GetActiveGenresWithLabelsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetGenresWithLabelsSql;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var genres = new List<StoreGenre>();
        while (await reader.ReadAsync(cancellationToken))
        {
            genres.Add(new StoreGenre(
                reader.GetGuid(StoreGenreColumns.GenreId),
                reader.GetString(StoreGenreColumns.Name),
                reader.GetString(StoreGenreColumns.DisplayName),
                reader.GetInt32(StoreGenreColumns.Priority)));
        }

        return genres;
    }

    public async Task<List<OpenCriticGame>> GetAllOpenCriticGamesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetOpenCriticGamesSql;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var games = new List<OpenCriticGame>();
        while (await reader.ReadAsync(cancellationToken))
        {
            games.Add(new OpenCriticGame(
                reader.GetInt32(OpenCriticGameColumns.OcGameId),
                reader.GetString(OpenCriticGameColumns.Name),
                reader.IsDBNull(OpenCriticGameColumns.TopCriticScore) ? null : reader.GetDouble(OpenCriticGameColumns.TopCriticScore),
                reader.IsDBNull(OpenCriticGameColumns.Tier) ? null : reader.GetString(OpenCriticGameColumns.Tier),
                reader.IsDBNull(OpenCriticGameColumns.PercentRecommended) ? null : reader.GetDouble(OpenCriticGameColumns.PercentRecommended)));
        }

        return games;
    }

    public async Task<RawgCacheEntry?> GetRawgCacheAsync(string title, CancellationToken cancellationToken = default)
    {
        var normalizedTitle = RawgMatcher.Normalize(title);
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetRawgCacheSql;
        cmd.AddParam(CuratorSqlParameters.NormalizedTitle, normalizedTitle);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new RawgCacheEntry(
            reader.GetString(RawgCacheColumns.NormalizedTitle),
            reader.IsDBNull(RawgCacheColumns.RawgGameId) ? null : reader.GetInt32(RawgCacheColumns.RawgGameId),
            reader.IsDBNull(RawgCacheColumns.Raw) ? null : reader.GetString(RawgCacheColumns.Raw));
    }

    public async Task SaveRawgCacheAsync(
        string title,
        int? rawgGameId,
        string? raw,
        CancellationToken cancellationToken = default)
    {
        var normalizedTitle = RawgMatcher.Normalize(title);
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = SaveRawgCacheSql;
        cmd.AddParam(CuratorSqlParameters.NormalizedTitle, normalizedTitle);
        cmd.AddParam(CuratorSqlParameters.RawgGameId, rawgGameId);
        cmd.AddParam(CuratorSqlParameters.Raw, raw);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<PsnCatalogCacheEntry?> GetPsnCatalogCacheAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetPsnCatalogCacheSql;
        cmd.AddParam(CuratorSqlParameters.TitleId, titleId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new PsnCatalogCacheEntry(
            reader.GetString(PsnCatalogColumns.TitleId),
            reader.IsDBNull(PsnCatalogColumns.ConceptId) ? null : reader.GetString(PsnCatalogColumns.ConceptId),
            reader.IsDBNull(PsnCatalogColumns.Genres) ? [] : reader.GetValue(PsnCatalogColumns.Genres) as string[] ?? [],
            reader.IsDBNull(PsnCatalogColumns.StarRating) ? null : reader.GetDouble(PsnCatalogColumns.StarRating),
            reader.IsDBNull(PsnCatalogColumns.Publisher) ? null : reader.GetString(PsnCatalogColumns.Publisher),
            reader.IsDBNull(PsnCatalogColumns.ReleaseDate) ? null : reader.GetFieldValue<DateOnly>(PsnCatalogColumns.ReleaseDate),
            reader.IsDBNull(PsnCatalogColumns.CoverImageUrl) || !Uri.TryCreate(reader.GetString(PsnCatalogColumns.CoverImageUrl), UriKind.Absolute, out var cover) ? null : cover,
            reader.IsDBNull(PsnCatalogColumns.ContentRating) ? null : reader.GetString(PsnCatalogColumns.ContentRating),
            reader.IsDBNull(PsnCatalogColumns.RatingAuthority) ? null : reader.GetString(PsnCatalogColumns.RatingAuthority),
            reader.IsDBNull(PsnCatalogColumns.Multiplayer) ? null : reader.GetBoolean(PsnCatalogColumns.Multiplayer),
            reader.IsDBNull(PsnCatalogColumns.ConceptFetchedAt) ? null : reader.GetFieldValue<DateTimeOffset>(PsnCatalogColumns.ConceptFetchedAt),
            reader.IsDBNull(PsnCatalogColumns.ConceptType) ? null : reader.GetString(PsnCatalogColumns.ConceptType));
    }

    public async Task SavePsnCatalogCacheAsync(
        PsnCatalogCacheEntry entry,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = SavePsnCatalogCacheSql;
        cmd.AddParam(CuratorSqlParameters.TitleId, entry.TitleId);
        cmd.AddParam(CuratorSqlParameters.ConceptId, entry.ConceptId);
        cmd.AddParam(CuratorSqlParameters.Genres, entry.Genres.ToArray());
        cmd.AddParam(CuratorSqlParameters.StarRating, entry.StarRating);
        cmd.AddParam(CuratorSqlParameters.Publisher, entry.Publisher);
        cmd.AddParam(CuratorSqlParameters.ReleaseDate, entry.ReleaseDate);
        cmd.AddParam(CuratorSqlParameters.CoverImageUrl, entry.CoverImageUrl?.OriginalString);
        cmd.AddParam(CuratorSqlParameters.ContentRating, entry.ContentRating);
        cmd.AddParam(CuratorSqlParameters.RatingAuthority, entry.RatingAuthority);
        cmd.AddParam(CuratorSqlParameters.Multiplayer, entry.Multiplayer);
        cmd.AddParam(CuratorSqlParameters.ConceptType, entry.ConceptType);
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        if (entry.ConceptId is not null
            && string.Equals(entry.ConceptType, ContentKinds.ApplicationConceptType, StringComparison.Ordinal))
        {
            await using var classify = connection.CreateCommand();
            classify.CommandText = ClassifyMediaAppSql;
            classify.AddParam(CuratorSqlParameters.ContentKind, ContentKinds.MediaApp);
            classify.AddParam(CuratorSqlParameters.ConceptId, entry.ConceptId);
            await classify.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task<List<EnrichmentNeed>> GetEnrichmentNeedsAsync(
        IReadOnlyCollection<Guid> gameIds,
        CancellationToken cancellationToken = default)
    {
        if (gameIds.Count == 0)
        {
            return [];
        }

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetEnrichmentNeedsSql;
        cmd.AddParam(CuratorSqlParameters.GameIds, gameIds.ToArray());
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var needs = new List<EnrichmentNeed>();
        while (await reader.ReadAsync(cancellationToken))
        {
            needs.Add(new EnrichmentNeed(
                reader.GetGuid(EnrichmentNeedColumns.GameId),
                reader.GetBoolean(EnrichmentNeedColumns.Rawg),
                reader.GetBoolean(EnrichmentNeedColumns.OpenCritic),
                reader.GetBoolean(EnrichmentNeedColumns.Psn)));
        }

        return needs;
    }

    public async Task<List<ActiveGenre>> GetActiveGenresAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetActiveGenresSql;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var genres = new List<ActiveGenre>();
        while (await reader.ReadAsync(cancellationToken))
        {
            genres.Add(new ActiveGenre(
                reader.GetGuid(ActiveGenreColumns.GenreId),
                reader.GetString(ActiveGenreColumns.Name),
                reader.GetInt32(ActiveGenreColumns.Priority)));
        }

        return genres;
    }

    public async Task SaveGameEnrichmentAsync(
        Guid gameId,
        Guid? genreId,
        Guid? subgenreId,
        GameEnrichmentSignals signals,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = SaveGameEnrichmentSql;
        cmd.AddParam(CuratorSqlParameters.GameId, gameId);
        cmd.AddParam(CuratorSqlParameters.GenreId, genreId);
        cmd.AddParam(CuratorSqlParameters.SubgenreId, subgenreId);
        cmd.AddParam(CuratorSqlParameters.ReleaseYear, signals.ReleaseYear);
        cmd.AddParam(CuratorSqlParameters.Developer, signals.Developer);
        cmd.AddParam(CuratorSqlParameters.Publisher, signals.Publisher);
        cmd.AddParam(CuratorSqlParameters.Esrb, signals.Esrb);
        cmd.AddParam(CuratorSqlParameters.Multiplayer, signals.Multiplayer);
        cmd.AddParam(CuratorSqlParameters.CriticalScore, signals.CriticalScore);
        cmd.AddParam(CuratorSqlParameters.OcScore, signals.OcScore);
        cmd.AddParam(CuratorSqlParameters.OcTier, signals.OcTier);
        cmd.AddParam(CuratorSqlParameters.OcPercentRecommended, signals.OcPercentRecommended);
        cmd.AddParam(CuratorSqlParameters.PsnRating, signals.PsnRating);
        cmd.AddParam(CuratorSqlParameters.PsnRatingCount, signals.PsnRatingCount);
        cmd.AddParam(CuratorSqlParameters.ScoreSource, signals.ScoreSource);
        cmd.AddParam(CuratorSqlParameters.AaaTier, signals.AaaTier);
        cmd.AddParam(CuratorSqlParameters.RawgEnriched, signals.RawgEnriched);
        cmd.AddParam(CuratorSqlParameters.OpencriticEnriched, signals.OpencriticEnriched);
        cmd.AddParam(CuratorSqlParameters.PsnEnriched, signals.PsnEnriched);
        cmd.AddParam(CuratorSqlParameters.RawgAttempted, signals.RawgAttempted);
        cmd.AddParam(CuratorSqlParameters.OpencriticAttempted, signals.OpencriticAttempted);
        cmd.AddParam(CuratorSqlParameters.PsnAttempted, signals.PsnAttempted);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<List<PublisherTierRule>> ListPublisherTierRulesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = ListPublisherTierRulesSql;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var rules = new List<PublisherTierRule>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rules.Add(new PublisherTierRule(
                reader.GetGuid(TierRuleColumns.TierId),
                reader.GetString(TierRuleColumns.Pattern),
                reader.GetString(TierRuleColumns.Tier),
                reader.GetString(TierRuleColumns.MatchKind)));
        }

        return rules;
    }

    public async Task<string?> GetPublisherTierRulesFingerprintAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetFingerprintSql;
        cmd.AddParam(CuratorSqlParameters.PassName, CurationPassNames.TierReclassification);
        var value = await cmd.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : value.ToString();
    }

    public async Task SetPublisherTierRulesFingerprintAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = SetFingerprintSql;
        cmd.AddParam(CuratorSqlParameters.PassName, CurationPassNames.TierReclassification);
        cmd.AddParam(CuratorSqlParameters.Fingerprint, fingerprint);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<int> ReclassifyTierAsync(
        IReadOnlyList<PublisherTierRule> rules,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        var tierRules = PublisherTierRuleSet.Prepare(rules);
        var changedGameIds = new List<Guid>();
        var changedTiers = new List<string?>();
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = ListGameTiersSql;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var publisher = reader.IsDBNull(GameTierColumns.Publisher) ? null : reader.GetString(GameTierColumns.Publisher);
                var developer = reader.IsDBNull(GameTierColumns.Developer) ? null : reader.GetString(GameTierColumns.Developer);
                var storedTier = reader.IsDBNull(GameTierColumns.AaaTier) ? null : reader.GetString(GameTierColumns.AaaTier);
                var newTier = tierRules.ClassifyTier(publisher) ?? tierRules.ClassifyTier(developer);
                if (string.Equals(newTier, storedTier, StringComparison.Ordinal))
                {
                    continue;
                }

                changedGameIds.Add(reader.GetGuid(GameTierColumns.GameId));
                changedTiers.Add(newTier);
            }
        }

        if (changedGameIds.Count == 0)
        {
            return 0;
        }

        await using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = UpdateGameTiersSql;
        updateCmd.AddParam(CuratorSqlParameters.GameIds, changedGameIds.ToArray());
        updateCmd.AddParam(CuratorSqlParameters.AaaTiers, changedTiers.ToArray());
        await updateCmd.ExecuteNonQueryAsync(cancellationToken);
        return changedGameIds.Count;
    }

    private static class StoreProductColumns
    {
        public const int GameId = 0;
        public const int CanonicalTitle = 1;
        public const int TitleId = 2;
        public const int StoreProductId = 3;
    }

    private static class StoreGenreColumns
    {
        public const int GenreId = 0;
        public const int Name = 1;
        public const int DisplayName = 2;
        public const int Priority = 3;
    }

    private static class OpenCriticGameColumns
    {
        public const int OcGameId = 0;
        public const int Name = 1;
        public const int TopCriticScore = 2;
        public const int Tier = 3;
        public const int PercentRecommended = 4;
    }

    private static class RawgCacheColumns
    {
        public const int NormalizedTitle = 0;
        public const int RawgGameId = 1;
        public const int Raw = 2;
    }

    private static class PsnCatalogColumns
    {
        public const int TitleId = 0;
        public const int ConceptId = 1;
        public const int Genres = 2;
        public const int StarRating = 3;
        public const int Publisher = 4;
        public const int ReleaseDate = 5;
        public const int CoverImageUrl = 6;
        public const int ContentRating = 7;
        public const int RatingAuthority = 8;
        public const int Multiplayer = 9;
        public const int ConceptFetchedAt = 10;
        public const int ConceptType = 11;
    }

    private static class EnrichmentNeedColumns
    {
        public const int GameId = 0;
        public const int Rawg = 1;
        public const int OpenCritic = 2;
        public const int Psn = 3;
    }

    private static class ActiveGenreColumns
    {
        public const int GenreId = 0;
        public const int Name = 1;
        public const int Priority = 2;
    }

    private static class TierRuleColumns
    {
        public const int TierId = 0;
        public const int Pattern = 1;
        public const int Tier = 2;
        public const int MatchKind = 3;
    }

    private static class GameTierColumns
    {
        public const int GameId = 0;
        public const int Publisher = 1;
        public const int Developer = 2;
        public const int AaaTier = 3;
    }
}
