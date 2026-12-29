namespace Functions.Curator.Library;

using System.Text.Json.Serialization;
using Functions.Curator.Jobs;
using JetBrains.Annotations;

[UsedImplicitly(ImplicitUseTargetFlags.WithMembers)]
public sealed record LibraryRefreshMessage : ICuratorJobMessage
{
    [JsonPropertyName(LibraryJsonNames.RunId)]
    public required Guid RunId { get; init; }

    [JsonPropertyName(LibraryJsonNames.IdentitySub)]
    public required Guid IdentitySub { get; init; }

    [JsonPropertyName(LibraryJsonNames.Seq)]
    public int Seq { get; init; }
}
