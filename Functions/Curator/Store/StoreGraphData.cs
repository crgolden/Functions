namespace Functions.Curator.Store;

using System.Text.Json.Serialization;

public sealed record StoreGraphData
{
    [JsonPropertyName(StoreJsonNames.ProductRetrieve)]
    public StoreProductNode? ProductRetrieve { get; init; }

    [JsonPropertyName(StoreJsonNames.CategoryGridRetrieve)]
    public StoreCategoryGrid? CategoryGridRetrieve { get; init; }
}
