using System.Collections;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.JavaScript.Options;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Memory;
using Jint;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Elsa.JavaScript.IntegrationTests;

public class HttpRequestScriptViewTests(ITestOutputHelper testOutputHelper)
{
    [Fact]
    public async Task WithoutHttpModule_LiveRequestIsWithheld()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper);
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<object>("Req", request)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();

        Assert.Null(await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
        Assert.Same(request, context.GetVariable<HttpRequest>("Req"));
    }

    [Fact]
    public async Task WithoutHttpModule_BlockedTypesAreNull()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper);
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Req", request),
            new Variable<object>("Response", request.HttpContext.Response),
            new Variable<object>("Services", request.HttpContext.RequestServices)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.NotNull(request.HttpContext.RequestServices.GetService(typeof(object)));
        Assert.Null(await evaluator.EvaluateAsync("return getResponse();", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getServices();", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
    }

    [Fact]
    public async Task AllowConfigurationAccess_DoesNotKeepLiveRequest_AndGetConfigReturnsValue()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options => options.AllowConfigurationAccess = true));
        await fixture.BuildAsync();
        ((ConfigurationManager)fixture.Services.GetRequiredService<IConfiguration>())["Probe"] = "ok";
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<object>("Req", request)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Null(await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
        Assert.Equal("function", await evaluator.EvaluateAsync("return typeof getConfig;", typeof(string), context) as string);
        Assert.Equal("ok", await evaluator.EvaluateAsync("return getConfig('Probe');", typeof(string), context) as string);
    }

    [Fact]
    public async Task HostWrapHandler_StillWithholdsLiveRequest()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript((JintOptions jintOptions) => jintOptions.ConfigureEngineOptions(engineOptions =>
                engineOptions.SetWrapObjectHandler((engine, target, type) => Jint.Runtime.Interop.ObjectWrapper.Create(engine, target, type)))));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<object>("Req", request)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Null(await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
    }

    [Fact]
    public async Task WithoutHttpModule_CustomFeatureCollection_IsWithheld()
    {
        var features = new CustomFeatureCollection();
        var fixture = new WorkflowTestFixture(testOutputHelper);
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Features", features)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Null(await evaluator.EvaluateAsync("return getFeatures();", typeof(object), context));
    }

    [Fact]
    public async Task AllowLiveHttpRequestAccess_WithoutHttpModule_RestoresLiveObjects()
    {
        var request = CreateRequest();
        var features = new CustomFeatureCollection();
        var configuration = new ConfigurationBuilder().Build();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options => options.AllowLiveHttpRequestAccess = true));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Req", request),
            new Variable<object>("Services", request.HttpContext.RequestServices),
            new Variable<object>("Features", features),
            new Variable<object>("Configuration", configuration)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Same(request, await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
        Assert.Same(request.HttpContext.RequestServices, await evaluator.EvaluateAsync("return getServices();", typeof(object), context));
        Assert.Same(features, await evaluator.EvaluateAsync("return getFeatures();", typeof(object), context));
        Assert.Same(configuration, await evaluator.EvaluateAsync("return getConfiguration();", typeof(object), context));
    }

    [Fact]
    public void ShellSetting_BindsToJintOptions()
    {
        var services = new ServiceCollection();
        var feature = new Elsa.Expressions.JavaScript.ShellFeatures.JavaScriptFeature
        {
            AllowLiveHttpRequestAccess = true
        };
        feature.ConfigureServices(services);
        Assert.True(services.BuildServiceProvider().GetRequiredService<IOptions<JintOptions>>().Value.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public void OneKeyConfigurationBind_SetsAllowLiveHttpRequestAccess()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.Configure<JintOptions>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowLiveHttpRequestAccess"] = "true" })
            .Build());
        Assert.True(services.BuildServiceProvider().GetRequiredService<IOptions<JintOptions>>().Value.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public void OneKeyConfigurationBind_AbsentKeyLeavesAllowLiveHttpRequestAccessDefault()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.Configure<JintOptions>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowLiveHttpRequestAccess"] = null })
            .Build());
        Assert.False(services.BuildServiceProvider().GetRequiredService<IOptions<JintOptions>>().Value.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public async Task ByteArrayResult_PassesThroughUnchanged_WithoutView()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var fixture = new WorkflowTestFixture(testOutputHelper);
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<byte[]>("Bytes", bytes)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        var result = await evaluator.EvaluateAsync("return getBytes();", typeof(object), context);
        Assert.Same(bytes, result);
    }

    private static HttpRequest CreateRequest()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.RequestServices = new ServiceCollection().AddSingleton<object>(new object()).BuildServiceProvider();
        httpContext.Request.Method = "POST";
        httpContext.Request.Headers.Authorization = "secret";
        httpContext.Request.Headers["X-Request-Id"] = "abc";
        return httpContext.Request;
    }

    private sealed class CustomFeatureCollection : IFeatureCollection
    {
        public object? this[Type key]
        {
            get => null;
            set { }
        }

        public TFeature? Get<TFeature>() => default;
        public void Set<TFeature>(TFeature? instance) { }
        public IEnumerator<KeyValuePair<Type, object>> GetEnumerator() => Enumerable.Empty<KeyValuePair<Type, object>>().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsReadOnly => true;
        public int Revision => 0;
    }
}
