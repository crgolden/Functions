using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.Identity;
using Elastic.CommonSchema;
using Elastic.Ingest.Elasticsearch;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using Elastic.Transport;
using Functions;
using Functions.Curator;
using Functions.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Npgsql;
using OpenAI.Responses;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

Telemetry.SemanticConventions.OptInToStableDatabaseConventionsUnlessAlreadyChosen();
var builder = FunctionsApplication.CreateBuilder(args);
builder.ConfigureFunctionsWebApplication();
builder.UseMiddleware<ExceptionHandlingMiddleware>();
ResponsesClient responsesClient;
var openAIEndpoint = builder.Configuration.GetRequired<Uri>(HostingConstants.OpenAIEndpointKey);
var responsesClientOptions = new ResponsesClientOptions
{
    Endpoint = new Uri($"{openAIEndpoint}{HostingConstants.OpenAIApiPath}"),
    RetryPolicy = new ClientRetryPolicy(0),
};
if (builder.Environment.IsProduction())
{
    var tokenCredential = new DefaultAzureCredential();
    var authenticationPolicy = new BearerTokenPolicy(tokenCredential, HostingConstants.CognitiveServicesScope);
    responsesClient = new ResponsesClient(authenticationPolicy, responsesClientOptions);
    var elasticsearchNode = builder.Configuration.GetRequired<Uri>(HostingConstants.ElasticsearchNodeKey);
    var alloyEndpoint = builder.Configuration.GetRequired<Uri>(HostingConstants.AlloyEndpointKey);
    var blobUri = builder.Configuration.GetRequired<Uri>(HostingConstants.BlobUriKey);
    var dataProtectionKeyIdentifier = builder.Configuration.GetRequired<Uri>(HostingConstants.DataProtectionKeyIdentifierKey);
    var applicationName = builder.Configuration.GetRequired<string>(HostingConstants.SiteNameKey);
    var elasticsearchUsername = builder.Configuration.GetRequired<string>(HostingConstants.ElasticsearchUsernameKey);
    var elasticsearchPassword = builder.Configuration.GetRequired<string>(HostingConstants.ElasticsearchPasswordKey);
    builder.Logging.AddSerilog(new LoggerConfiguration()
        .ReadFrom.Configuration(builder.Configuration)
        .WriteTo.Elasticsearch(
            [elasticsearchNode],
            opts =>
            {
                opts.DataStream = new DataStreamName(
                    HostingConstants.LogStreamType, HostingConstants.LogStreamDataSet, nameof(Functions));
                opts.BootstrapMethod = BootstrapMethod.Failure;
                opts.TextFormatting.MapCustom = (ecsDocument, _) =>
                {
                    ecsDocument.Service ??= new Service();
                    ecsDocument.Service.Name = applicationName;
                    return ecsDocument;
                };
            },
            transport =>
            {
                var header = new BasicAuthentication(elasticsearchUsername, elasticsearchPassword);
                transport.Authentication(header);
            })
        .CreateLogger());
    builder.Services
        .AddOpenTelemetry()
        .ConfigureResource(rb => rb
            .AddService(applicationName, null, typeof(Program).Assembly.GetName().Version?.ToString() ?? HostingConstants.UnknownVersion)
            .AddAttributes(new Dictionary<string, object>
            {
                [HostingConstants.DeploymentEnvironmentAttribute] = builder.Environment.EnvironmentName.ToLowerInvariant(),
            }))
        .UseFunctionsWorkerDefaults()
        .WithMetrics(m => m
            .AddMeter(Telemetry.SourceName)
            .AddRuntimeInstrumentation()
            .AddOtlpExporter(o => o.Endpoint = alloyEndpoint))
        .WithTracing(t => t
            .SetSampler(new AlwaysOnSampler())
            .AddSource(Telemetry.SourceName)
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRedisInstrumentation()
            .AddNpgsql()
            .AddSqlClientInstrumentation()
            .AddOtlpExporter(o => o.Endpoint = alloyEndpoint));
    builder.Services
        .AddDataProtection()
        .SetApplicationName(applicationName)
        .PersistKeysToAzureBlobStorage(blobUri, tokenCredential)
        .ProtectKeysWithAzureKeyVault(dataProtectionKeyIdentifier, tokenCredential);
}
else
{
    var openAIApiKey = builder.Configuration.GetRequired<string>(HostingConstants.OpenAIApiKeyKey);
    var credential = new ApiKeyCredential(openAIApiKey);
    responsesClient = new ResponsesClient(credential, responsesClientOptions);
    builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
}

builder.Services.AddCuratorServices(builder.Configuration, responsesClient);

await builder.Build().RunAsync();
