namespace Functions.Curator.Rawg;

using System.Text.Json.Serialization;
using JetBrains.Annotations;

[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record RawgSearchPlatform
{
    [JsonPropertyName(RawgJsonNames.Id)]
    public int? Id { get; init; }

    [JsonPropertyName(RawgJsonNames.Name)]
    public string? Name { get; init; }
}
