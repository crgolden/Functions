namespace Functions.Curator.Catalog;

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Functions.Curator.Library;
using Functions.Curator.Psn;

public static partial class CanonicalizationService
{
    public const int UnrankedEdition = 99;

    private const char GroupKeySeparator = '';

    private const string TrademarkSymbolsPattern = "[™®©]";
    private const string TrademarkLettersPattern = @"TM\b";
    private const string EmptyParenthesesPattern = @"\(\s*\)";

    private static readonly FrozenSet<string> NonGamePackageTypes = FrozenSet.Create(
        StringComparer.Ordinal,
        "PS4MISC",
        "PS4AC",
        "PS4AL",
        "PSAC",
        "PSAL",
        "PSTRACK",
        "PSCONS",
        "PSSUBS");

    public static string? NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var decomposed = name.Normalize(NormalizationForm.FormKD);
        var withoutCombining = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                withoutCombining.Append(character);
            }
        }

        var normalized = TrademarkSymbols().Replace(withoutCombining.ToString(), string.Empty);
        normalized = TrademarkLetters().Replace(normalized, string.Empty);
        normalized = EmptyParentheses().Replace(normalized, string.Empty);
        var collapsed = CollapseWhitespace(normalized);
        return collapsed.Length == 0 ? null : collapsed;
    }

    public static int EditionRank(string name, IReadOnlyDictionary<string, int> ranks)
    {
        var lower = name.ToLowerInvariant();
        foreach (var (keyword, rank) in ranks.OrderBy(entry => entry.Value, Comparer<int>.Default))
        {
            if (lower.Contains(keyword, StringComparison.Ordinal))
            {
                return rank;
            }
        }

        return UnrankedEdition;
    }

    public static IReadOnlyList<CanonicalGame> Canonicalize(
        IReadOnlyList<EntitlementSnapshot> snapshots,
        IReadOnlyList<FranchiseRule> franchiseRules,
        IReadOnlyDictionary<string, int> editionRanks,
        IReadOnlyDictionary<NameOverrideKey, string> nameOverrides) =>
        Canonicalize(
            snapshots,
            franchiseRules,
            editionRanks,
            nameOverrides,
            new HashSet<string>(StringComparer.Ordinal));

    public static IReadOnlyList<CanonicalGame> Canonicalize(
        IReadOnlyList<EntitlementSnapshot> snapshots,
        IReadOnlyList<FranchiseRule> franchiseRules,
        IReadOnlyDictionary<string, int> editionRanks,
        IReadOnlyDictionary<NameOverrideKey, string> nameOverrides,
        IReadOnlySet<string> excludedConceptIds)
    {
        var nonGameTitles = TitlesClassifiedEntirelyAsNonGame(snapshots);
        var groups = new List<KeyValuePair<string, IReadOnlyList<GroupedEntry>>>();
        var groupIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var snapshot in snapshots)
        {
            if (IsExcluded(snapshot, excludedConceptIds, nonGameTitles))
            {
                continue;
            }

            var conceptId = snapshot.ConceptId;
            var overriddenName = conceptId is null || snapshot.ProductId is null
                ? null
                : nameOverrides.GetValueOrDefault(new NameOverrideKey(conceptId, snapshot.ProductId));
            var name = NormalizeName(
                FirstNonEmpty(overriddenName, snapshot.TitleMetaName, snapshot.GameMetaName));
            if (name is null)
            {
                continue;
            }

            var entry = new GroupedEntry(
                name,
                snapshot.PackageType,
                conceptId,
                snapshot.ProductId,
                snapshot.EntitlementId,
                snapshot.Active,
                snapshot.TitleId)
            {
                Platforms = ResolvePlatforms(snapshot),
            };

            var key = conceptId is null ? name : ProductGroupKey(conceptId, name, editionRanks);
            if (groupIndexByKey.TryGetValue(key, out var existing))
            {
                ((List<GroupedEntry>)groups[existing].Value).Add(entry);
            }
            else
            {
                groupIndexByKey[key] = groups.Count;
                groups.Add(new KeyValuePair<string, IReadOnlyList<GroupedEntry>>(key, new List<GroupedEntry> { entry }));
            }
        }

        return MergeService.MergeByProductIdAndName(groups)
            .Select(entries => ToCanonicalGame(entries, franchiseRules, editionRanks))
            .OrderBy(game => game.CanonicalTitle.ToLowerInvariant(), StringComparer.Ordinal)
            .ToList();
    }

    internal static string ProductGroupKey(
        string conceptId,
        string name,
        IReadOnlyDictionary<string, int> editionRanks) =>
        conceptId + GroupKeySeparator + EditionFamily(name, editionRanks);

    internal static string EditionFamily(string name, IReadOnlyDictionary<string, int> editionRanks)
    {
        var family = name.ToLowerInvariant();
        foreach (var keyword in editionRanks.Keys)
        {
            family = family.Replace(keyword, string.Empty, StringComparison.Ordinal);
        }

        return CollapseWhitespace(family);
    }

    [GeneratedRegex(TrademarkSymbolsPattern)]
    private static partial Regex TrademarkSymbols();

    [GeneratedRegex(TrademarkLettersPattern)]
    private static partial Regex TrademarkLetters();

    [GeneratedRegex(EmptyParenthesesPattern)]
    private static partial Regex EmptyParentheses();

    private static string CollapseWhitespace(string text) =>
        string.Join(' ', text.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries));

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));

    private static bool IsExcluded(
        EntitlementSnapshot snapshot,
        IReadOnlySet<string> excludedConceptIds,
        HashSet<string> nonGameTitles)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.ConceptId) && excludedConceptIds.Contains(snapshot.ConceptId))
        {
            return true;
        }

        var isMediaApp = string.Equals(snapshot.PackageType, ContentKinds.MediaAppPackageType, StringComparison.Ordinal);
        return TitlePlatform.IsNonTitleEntitlement(snapshot.TitleId)
            || (snapshot.IsGame == false && !isMediaApp)
            || (snapshot.PackageType is { } packageType && NonGamePackageTypes.Contains(packageType))
            || (snapshot.PackageType is null && snapshot.TitleId is not null && nonGameTitles.Contains(snapshot.TitleId));
    }

    private static HashSet<string> TitlesClassifiedEntirelyAsNonGame(IReadOnlyList<EntitlementSnapshot> snapshots)
    {
        var typesByTitleId = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var snapshot in snapshots)
        {
            if (string.IsNullOrWhiteSpace(snapshot.TitleId) || snapshot.PackageType is null)
            {
                continue;
            }

            if (!typesByTitleId.TryGetValue(snapshot.TitleId, out var types))
            {
                types = new HashSet<string>(StringComparer.Ordinal);
                typesByTitleId[snapshot.TitleId] = types;
            }

            types.Add(snapshot.PackageType);
        }

        return typesByTitleId
            .Where(entry => entry.Value.IsSubsetOf(NonGamePackageTypes))
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> ResolvePlatforms(EntitlementSnapshot snapshot)
    {
        var fromAttributes = snapshot.PlatformIds
            .Select(TitlePlatform.NormalizePlatformId)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        if (fromAttributes.Count > 0)
        {
            return fromAttributes;
        }

        var fromTitleId = TitlePlatform.PlatformForTitleId(snapshot.TitleId);
        return fromTitleId is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal) { fromTitleId };
    }

    private static CanonicalGame ToCanonicalGame(
        IReadOnlyList<GroupedEntry> entries,
        IReadOnlyList<FranchiseRule> franchiseRules,
        IReadOnlyDictionary<string, int> editionRanks)
    {
        var hasPs4 = entries.Any(entry =>
            string.Equals(entry.PackageType, ContentKinds.Ps4GamePackageType, StringComparison.Ordinal));
        var winner = entries[0];
        var winningKey = EditionSortKey(winner, editionRanks);
        foreach (var candidate in entries.Skip(1))
        {
            var key = EditionSortKey(candidate, editionRanks);
            if (Comparer<(int Inactive, int NotPs5Native, int Edition)>.Default.Compare(key, winningKey) < 0)
            {
                winner = candidate;
                winningKey = key;
            }
        }

        return new CanonicalGame(
            winner.Name,
            string.Equals(winner.PackageType, ContentKinds.Ps5GamePackageType, StringComparison.Ordinal),
            hasPs4,
            FranchiseAssigner.AssignFranchise(winner.Name, franchiseRules),
            winner.ProductId,
            entries
                .Select(entry => entry.ConceptId)
                .OfType<string>()
                .Where(conceptId => conceptId.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(conceptId => conceptId, StringComparer.Ordinal)
                .ToList(),
            winner.EntitlementId)
        {
            Active = entries.Any(entry => entry.Active != false),
            WinningTitleId = winner.TitleId,
            Platforms = entries
                .SelectMany(entry => entry.Platforms)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(platform => platform, StringComparer.Ordinal)
                .ToList(),
            ContentKind = ContentKindOf(entries),
        };
    }

    private static ContentKind? ContentKindOf(IReadOnlyList<GroupedEntry> entries)
    {
        var kinds = entries
            .Select(entry => ContentKinds.FromPackageType(entry.PackageType))
            .OfType<ContentKind>()
            .Distinct(EqualityComparer<ContentKind>.Default)
            .ToList();
        return kinds.Count == 1 ? kinds[0] : null;
    }

    private static (int Inactive, int NotPs5Native, int Edition) EditionSortKey(
        GroupedEntry entry,
        IReadOnlyDictionary<string, int> editionRanks) =>
        (entry.Active != false ? 0 : 1,
         string.Equals(entry.PackageType, ContentKinds.Ps5GamePackageType, StringComparison.Ordinal) ? 0 : 1,
         EditionRank(entry.Name, editionRanks));
}
