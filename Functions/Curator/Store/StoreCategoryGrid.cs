namespace Functions.Curator.Store;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

public sealed record StoreCategoryGrid
{
    internal const string ProductsJsonName = "products";

    [JsonPropertyName(StoreJsonNames.ReportingName)]
    public string? ReportingName { get; init; }

    [JsonPropertyName(StoreJsonNames.PageInfo)]
    public StoreCategoryPageInfo? PageInfo { get; init; }

    [JsonPropertyName(ProductsJsonName)]
    [JsonConverter(typeof(StoreCategoryProductsConverter))]
    [AllowNull]
    public IReadOnlyList<StoreCategoryProduct> Products { get => field; init => field = value ?? []; } = [];
}
