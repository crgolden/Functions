namespace Functions.Tests.Unit.TestSupport;

using System.Globalization;
using System.Text.Json;

internal static class HostJson
{
    internal static TimeSpan FunctionTimeout { get; } = ReadFunctionTimeout();

    private static TimeSpan ReadFunctionTimeout()
    {
        using var stream = typeof(HostJson).Assembly.GetManifestResourceStream(AzureFunctionsHostFixtureConstants.HostFileName)
            ?? throw new InvalidOperationException($"{AzureFunctionsHostFixtureConstants.HostFileName} is not embedded in {typeof(HostJson).Assembly.FullName}.");
        using var document = JsonDocument.Parse(stream);
        return TimeSpan.Parse(
            document.RootElement.GetProperty(AzureFunctionsHostFixtureConstants.FunctionTimeoutPropertyName).GetString()
                ?? throw new InvalidOperationException($"{AzureFunctionsHostFixtureConstants.HostFileName} carries no {AzureFunctionsHostFixtureConstants.FunctionTimeoutPropertyName}."),
            CultureInfo.InvariantCulture);
    }
}
