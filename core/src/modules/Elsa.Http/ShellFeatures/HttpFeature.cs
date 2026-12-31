using System.Net;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Common.Serialization;
using Elsa.Extensions;
using Elsa.Http.Bookmarks;
using Elsa.Http.ContentWriters;
using Elsa.Http.DownloadableContentHandlers;
using Elsa.Http.FileCaches;
using Elsa.Http.Handlers;
using Elsa.Http.Options;
using Elsa.Http.Parsers;
using Elsa.Http.PortResolvers;
using Elsa.Http.Resilience;
using Elsa.Http.Selectors;
using Elsa.Http.Services;
using Elsa.Http.Tasks;
using Elsa.Http.TriggerPayloadValidators;
using Elsa.Http.UIHints;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.Liquid.Contracts;
using Elsa.Http.Scripting.JavaScript;
using Elsa.Http.Scripting.Liquid;
using Elsa.Resilience.Extensions;
using Elsa.Resilience.ShellFeatures;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Extensions;
using Elsa.Workflows.Options;
using Elsa.Workflows;
using Elsa.Platform.PackageManifest.Generator.Hints;
using FluentStorage;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Elsa.Http.ShellFeatures;

/// <summary>
/// Installs services related to HTTP services and activities.
/// </summary>
[ManifestFeatureCategory("HTTP")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(
    DisplayName = "HTTP",
    Description = "Provides HTTP-related activities and services for workflow execution",
    DependsOn = [typeof(HttpJavaScriptFeature), typeof(ResilienceFeature)])]
[UsedImplicitly]
public class HttpFeature : IMiddlewareShellFeature
{
    /// <summary>
    /// The <see cref="HttpActivityOptions"/> to configure.
    /// </summary>
    public HttpActivityOptions HttpActivityOptions { get; set; } = new();

    /// <summary>
    /// The order of the HTTP workflows middleware in the shell pipeline.
    /// </summary>
    // Must stay above any shell authentication step (the modular server's runs at -1000) so HTTP endpoints see the user.
    public const int MiddlewareOrder = 0;

    /// <inheritdoc />
    public int Order => MiddlewareOrder;

    /// <summary>
    /// A delegate to configure <see cref="HttpFileCacheOptions"/>.
    /// </summary>
    public Action<HttpFileCacheOptions>? ConfigureHttpFileCacheOptions { get; set; }

    /// <summary>
    /// A delegate that is invoked when authorizing an inbound HTTP request.
    /// </summary>
    public Func<IServiceProvider, IHttpEndpointAuthorizationHandler> HttpEndpointAuthorizationHandler { get; set; } = sp => sp.GetRequiredService<AuthenticationBasedHttpEndpointAuthorizationHandler>();

    /// <summary>
    /// A delegate that is invoked when an HTTP workflow faults.
    /// </summary>
    public Func<IServiceProvider, IHttpEndpointFaultHandler> HttpEndpointWorkflowFaultHandler { get; set; } = sp => sp.GetRequiredService<DefaultHttpEndpointFaultHandler>();

    /// <summary>
    /// A delegate to configure the <see cref="IContentTypeProvider"/>.
    /// </summary>
    public Func<IServiceProvider, IContentTypeProvider> ContentTypeProvider { get; set; } = _ => new FileExtensionContentTypeProvider();

    /// <summary>
    /// A delegate to configure the <see cref="IFileCacheStorageProvider"/>.
    /// </summary>
    public Func<IServiceProvider, IFileCacheStorageProvider> FileCache { get; set; } = sp =>
    {
        var options = sp.GetRequiredService<IOptions<HttpFileCacheOptions>>().Value;
        var blobStorage = StorageFactory.Blobs.DirectoryFiles(options.LocalCacheDirectory);
        return new BlobFileCacheStorageProvider(blobStorage);
    };

    /// <summary>
    /// A delegate to configure the <see cref="HttpClient"/> used when by the <see cref="FlowSendHttpRequest"/> and <see cref="SendHttpRequest"/> activities.
    /// </summary>
    public Action<IServiceProvider, HttpClient> HttpClient { get; set; } = (_, _) => { };

    /// <summary>
    /// A delegate to configure the <see cref="HttpClientBuilder"/> for <see cref="HttpClient"/>.
    /// </summary>
    public Action<IHttpClientBuilder> HttpClientBuilder { get; set; } = _ => { };

    /// <summary>
    /// A list of <see cref="IHttpCorrelationIdSelector"/> types to register with the service collection.
    /// </summary>
    public ICollection<Type> HttpCorrelationIdSelectorTypes { get; } = new List<Type>
    {
        typeof(HeaderHttpCorrelationIdSelector),
        typeof(QueryStringHttpCorrelationIdSelector)
    };

    /// <summary>
    /// A list of <see cref="IHttpWorkflowInstanceIdSelector"/> types to register with the service collection.
    /// </summary>
    public ICollection<Type> HttpWorkflowInstanceIdSelectorTypes { get; } = new List<Type>
    {
        typeof(HeaderHttpWorkflowInstanceIdSelector),
        typeof(QueryStringHttpWorkflowInstanceIdSelector)
    };

    public void ConfigureServices(IServiceCollection services)
    {
        // Register HTTP activities.
        services.AddActivitiesFrom<HttpFeature>();

        // Register HTTP variable types.
        services.AddVariableDescriptors([
            new(typeof(HttpRouteData), "HTTP", null),
            new(typeof(HttpRequest), "HTTP", null),
            new(typeof(HttpResponse), "HTTP", null),
            new(typeof(HttpResponseMessage), "HTTP", null),
            new(typeof(HttpHeaders), "HTTP", null),
            new(typeof(IFormFile), "HTTP", null),
            new(typeof(HttpFile), "HTTP", null),
            new(typeof(Downloadable), "HTTP", null),
        ]);

        // Register the HTTP resilience strategy.
        services.AddResilienceStrategy<HttpResilienceStrategy>();

        var configureFileCacheOptions = ConfigureHttpFileCacheOptions ?? (options => { options.TimeToLive = TimeSpan.FromDays(7); });

        services.Configure<HttpActivityOptions>(options =>
        {
            options.BasePath = HttpActivityOptions.BasePath;
            options.RemoteDownloadHosts = HttpActivityOptions.RemoteDownloadHosts;
            options.BaseUrl = HttpActivityOptions.BaseUrl;
            options.AvailableContentTypes = HttpActivityOptions.AvailableContentTypes;
            options.WriteHttpResponseSynchronously = HttpActivityOptions.WriteHttpResponseSynchronously;
            options.MaxResponseBodySize = HttpActivityOptions.MaxResponseBodySize;
        });

        services.Configure(configureFileCacheOptions);

        var httpClientBuilder = services.AddHttpClient<SendHttpRequestBase>(HttpClient);
        HttpClientBuilder(httpClientBuilder);
        httpClientBuilder.WithResponseBodyLimit();

        services
            .AddScoped<IRouteMatcher, RouteMatcher>()
            .AddScoped<IRouteTable, RouteTable>()
            .AddScoped<IAbsoluteUrlProvider, DefaultAbsoluteUrlProvider>()
            .AddScoped<IRouteTableUpdater, DefaultRouteTableUpdater>()
            .AddScoped<IHttpWorkflowLookupService, HttpWorkflowLookupService>()
            .AddScoped(ContentTypeProvider)
            .AddHttpContextAccessor()

            // Handlers.
            .AddNotificationHandler<UpdateRouteTable>()
            .AddNotificationHandler<ConfigureLiquidHttpRequestSnapshot>()
            .AddSingleton<IJavaScriptValueMapper, HttpRequestJavaScriptMapper>()
            .AddSingleton<ILiquidValueMapper, HttpRequestLiquidMapper>()
            .AddSingleton<IWorkflowDiagnosticProvider, HttpEndpointPolicyDiagnostics>()

            // Content parsers.
            .AddSingleton<IHttpContentParser, JsonHttpContentParser>()
            .AddSingleton<IHttpContentParser, XmlHttpContentParser>()
            .AddSingleton<IHttpContentParser, PlainTextHttpContentParser>()
            .AddSingleton<IHttpContentParser, TextHtmlHttpContentParser>()
            .AddSingleton<IHttpContentParser, FileHttpContentParser>()

            // HTTP content factories.
            .AddScoped<IHttpContentFactory, TextContentFactory>()
            .AddScoped<IHttpContentFactory, JsonContentFactory>()
            .AddScoped<IHttpContentFactory, XmlContentFactory>()
            .AddScoped<IHttpContentFactory, FormUrlEncodedHttpContentFactory>()
            .AddScoped<IHttpContentFactory, MultipartFormDataHttpContentFactory>()

            // Activity property options providers.
            .AddScoped<IPropertyUIHandler, HttpContentTypeOptionsProvider>()
            .AddScoped<IPropertyUIHandler, HttpEndpointPathUIHandler>()

            // Default providers.
            .AddScoped<DefaultHttpEndpointBasePathProvider>()
            .AddScoped<IHttpEndpointBasePathProvider>(sp => sp.GetRequiredService<DefaultHttpEndpointBasePathProvider>())

            // Port resolvers.
            .AddScoped<IActivityResolver, SendHttpRequestActivityResolver>()

            // HTTP endpoint handlers.
            .AddScoped<AuthenticationBasedHttpEndpointAuthorizationHandler>()
            .AddScoped<AllowAnonymousHttpEndpointAuthorizationHandler>()
            .AddScoped<DefaultHttpEndpointFaultHandler>()
            .AddScoped<DefaultHttpEndpointRoutesProvider>()
            .AddScoped(HttpEndpointWorkflowFaultHandler)
            .AddScoped(HttpEndpointAuthorizationHandler)
            .AddScoped<IHttpEndpointRoutesProvider>(sp => sp.GetRequiredService<DefaultHttpEndpointRoutesProvider>())

            // Startup tasks.
            .AddStartupTask<UpdateRouteTableStartupTask>()

            // Downloadable content handlers.
            .AddScoped<IDownloadableManager, DefaultDownloadableManager>()
            .AddScoped<IDownloadableContentHandler, MultiDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, BinaryDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, StreamDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, FormFileDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, DownloadableDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, UrlDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, StringDownloadableContentHandler>()
            .AddScoped<IDownloadableContentHandler, HttpFileDownloadableContentHandler>()

            //Trigger payload validators.
            .AddTriggerPayloadValidator<HttpEndpointTriggerPayloadValidator, HttpEndpointBookmarkPayload>()

            // File caches.
            .AddScoped(FileCache)
            .AddScoped<ZipManager>()

            // AuthenticationBasedHttpEndpointAuthorizationHandler requires Authorization services.
            .AddAuthorization();

        // HTTP clients.
        services.AddHttpClient<IFileDownloader, HttpClientFileDownloader>()
            .ConfigurePrimaryHttpMessageHandler(HttpClientFileDownloader.CreateHandler)
            .WithResponseBodyLimit();

        // Add selectors.
        foreach (var httpCorrelationIdSelectorType in HttpCorrelationIdSelectorTypes)
            services.AddScoped(typeof(IHttpCorrelationIdSelector), httpCorrelationIdSelectorType);

        foreach (var httpWorkflowInstanceIdSelectorType in HttpWorkflowInstanceIdSelectorTypes)
            services.AddScoped(typeof(IHttpWorkflowInstanceIdSelector), httpWorkflowInstanceIdSelectorType);

        services.Configure<SerializationTypeOptions>(options =>
        {
            options.RegisterTypeAlias(typeof(HttpRequest), "HttpRequest");
            options.RegisterTypeAlias(typeof(HttpResponse), "HttpResponse");
            options.RegisterTypeAlias(typeof(HttpResponseMessage), "HttpResponseMessage");
            options.RegisterTypeAlias(typeof(HttpHeaders), "HttpHeaders");
            options.RegisterTypeAlias(typeof(HttpRouteData), "RouteData");
            options.RegisterTypeAlias(typeof(IFormFile), "FormFile");
            options.RegisterTypeAlias(typeof(IFormFile[]), "FormFile[]");
            options.RegisterTypeAlias(typeof(HttpFile), "HttpFile");
            options.RegisterTypeAlias(typeof(HttpFile[]), "HttpFile[]");
            options.RegisterTypeAlias(typeof(Downloadable), "Downloadable");
            options.RegisterTypeAlias(typeof(Downloadable[]), "Downloadable[]");
            options.RegisterTypeAlias(typeof(HttpStatusCode), nameof(HttpStatusCode));
            options.RegisterTypeAlias(typeof(HttpRequestException), nameof(HttpRequestException));
            options.RegisterTypeAlias(typeof(HttpEndpointBookmarkPayload), nameof(HttpEndpointBookmarkPayload));
        });
    }

    /// <inheritdoc />
    public void UseMiddleware(IApplicationBuilder app, IHostEnvironment? environment)
    {
        app.UseWorkflows();
    }
}
