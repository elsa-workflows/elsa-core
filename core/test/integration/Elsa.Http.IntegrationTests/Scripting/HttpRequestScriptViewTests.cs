using System.Collections;
using System.Collections.ObjectModel;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using Elsa.Expressions.Contracts;
using Elsa.Expressions.JavaScript.Activities;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.JavaScript.Options;
using Elsa.Expressions.Liquid.Contracts;
using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Jint;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Elsa.Http.IntegrationTests.Scripting;

public class HttpRequestScriptViewTests(ITestOutputHelper testOutputHelper)
{
    private readonly WorkflowTestFixture _fixture = new WorkflowTestFixture(testOutputHelper)
        .ConfigureElsa(elsa => elsa.UseHttp());

    public static TheoryData<string> RequestViewRoutes =>
    [
        "getReq()",
        "getVariable('Req')",
        "getInput('MyInput')",
        "getMyInput()",
        "getArg()",
        "getLastResult()"
    ];

    [Theory]
    [MemberData(nameof(RequestViewRoutes))]
    public async Task Route_ReturnsReadOnlyRequestView(string getter)
    {
        var request = CreateRequest();
        var (context, options) = await CreateRouteContextAsync(request, getter);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await AssertIsRequestView(evaluator, context, getter, options);
    }

    [Fact]
    public async Task VariablesReq_ReturnsReadOnlyRequestView_AndDoesNotReplaceLiveRequest()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await evaluator.EvaluateAsync("var m = variables.Req.Method;", typeof(object), context);
        Assert.Same(request, context.GetVariable<HttpRequest>("Req"));
        await AssertIsRequestView(evaluator, context, "variables.Req");
    }

    [Fact]
    public async Task GetOutputFrom_ReturnsReadOnlyRequestView()
    {
        var request = CreateRequest();
        var (context, evaluator) = await CreateProducerOutputContextAsync(request);
        await AssertIsRequestView(evaluator, context, "getOutputFrom('Producer')");
    }

    [Fact]
    public async Task GetResultFromActivity_ReturnsReadOnlyRequestView()
    {
        var request = CreateRequest();
        var (context, evaluator) = await CreateProducerOutputContextAsync(request);
        await AssertIsRequestView(evaluator, context, "getResultFromProducer()");
    }

    [Fact]
    public async Task RunJavaScript_ResultReadLater_IsReadOnlyView()
    {
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var reqVar = new Variable<HttpRequest>("Req", request);
        var copyVar = new Variable<object>("Copy", default!);
        var producer = new RunJavaScript
        {
            Id = "Producer",
            Name = "Producer",
            Script = new("return getReq();")
        };
        var reader = new RunJavaScript
        {
            Id = "Reader",
            Name = "Reader",
            Script = new("var last = getLastResult(); setVariable('Copy', last); return last == null ? 'missing' : (last.Method + ':' + (last.Headers['Authorization'] ? 'present' : 'absent'));")
        };
        var workflow = new Workflow
        {
            Variables = { reqVar, copyVar },
            Root = new Sequence { Activities = { producer, reader } }
        };

        var result = await _fixture.RunActivityAsync(workflow);
        var readerContext = result.Journal.ActivityExecutionContexts.Single(c => c.Activity.Id == "Reader");
        var output = result.WorkflowExecutionContext.GetLastResult()?.ToString();
        Assert.Equal("POST:absent", output);
        Assert.Same(request, readerContext.GetVariable<object>("Copy"));
    }

    [Fact]
    public async Task VariableExpressionCopy_IsReadOnlyViewInJavaScript()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var reqVar = context.GetWorkflowExecutionContext().Workflow.Variables.Single(v => v.Name == "Req");
        var evaluator = _fixture.Services.GetRequiredService<IExpressionEvaluator>();
        var copy = await evaluator.EvaluateAsync(new Expression("Variable", reqVar), typeof(HttpRequest), context);
        context.SetVariableInScope("Copy", copy);
        var js = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(js, context, "getVariable('Copy')");
    }

    [Fact]
    public async Task JavaScriptExpressionHandler_ArgsArg_ReturnsReadOnlyView()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync();
        var evaluator = _fixture.Services.GetRequiredService<IExpressionEvaluator>();
        await _fixture.BuildAsync();
        var options = new ExpressionEvaluatorOptions { Arguments = { ["Arg"] = request } };
        var expression = new Expression("JavaScript", "return { method: args.arg.Method, auth: args.arg.Headers['Authorization'] };");
        var result = await evaluator.EvaluateAsync(expression, typeof(object), context, options) as IDictionary<string, object>;
        Assert.NotNull(result);
        Assert.Equal("POST", result["method"]?.ToString());
        Assert.Null(result["auth"]);
    }

    [Fact]
    public async Task SetVar_WritesLiveRequest()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await evaluator.EvaluateAsync("setCopy(getReq());", typeof(object), context);
        Assert.Same(request, context.GetVariable<HttpRequest>("Copy"));
    }

    [Fact]
    public async Task NestedRoundTrip_RestoresLiveRequest()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var listResult = await evaluator.EvaluateAsync("return [getReq()];", typeof(object), context);
        var list = Assert.IsAssignableFrom<IList>(listResult);
        Assert.Same(request, list[0]);

        var objectResult = await evaluator.EvaluateAsync("return { inner: getReq() };", typeof(object), context);
        var objectMap = Assert.IsAssignableFrom<IDictionary<string, object>>(objectResult);
        Assert.Same(request, objectMap["inner"]);

        await evaluator.EvaluateAsync("setVariable('Copy', { inner: getReq() });", typeof(object), context);
        var copy = Assert.IsAssignableFrom<IDictionary<string, object>>(context.GetVariable<object>("Copy"));
        Assert.Same(request, copy["inner"]);
    }

    [Fact]
    public async Task NestedObjectArrayAndDictionary_ReturnReadOnlyView()
    {
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Bag", new Dictionary<string, object?>
            {
                ["inner"] = request,
                ["list"] = new object[] { request }
            })
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(evaluator, context, "getVariable('Bag').inner");
        await AssertIsRequestView(evaluator, context, "getVariable('Bag').list[0]");
    }

    [Fact]
    public async Task ConfigureEngineCallback_ReturnsReadOnlyView()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript(options => options.ConfigureEngine(engine => engine.SetValue("hostReq", request)));
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync();
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(evaluator, context, "hostReq");
    }

    [Fact]
    public async Task FilteredHeaders_AreCaseInsensitive_AndMissingKeyDoesNotThrow()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var script = """
            var h = getReq().Headers;
            return {
              missingAuth: h['Authorization'],
              missingCookie: h['Cookie'],
              missingOther: h['X-Does-Not-Exist'],
              id: h['X-Request-Id'],
              idLower: h['x-request-id'],
              contains: h.ContainsKey('x-request-id')
            };
            """;
        var result = await evaluator.EvaluateAsync(script, typeof(object), context) as IDictionary<string, object>;
        Assert.NotNull(result);
        Assert.Null(result["missingAuth"]);
        Assert.Null(result["missingCookie"]);
        Assert.Null(result["missingOther"]);
        Assert.Equal("abc", result["id"]?.ToString());
        Assert.Equal("abc", result["idLower"]?.ToString());
        Assert.Equal(true, result["contains"]);
    }

    [Fact]
    public async Task Snapshot_CannotBeMutated_IncludingHeaderKeys()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var script = """
            const r = getReq();
            try { r.Headers['X-Request-Id'] = 'mutated'; } catch (e) {}
            return { id: r.Headers['X-Request-Id'], extra: r.Headers['x'] };
            """;
        var result = await evaluator.EvaluateAsync(script, typeof(object), context) as IDictionary<string, object>;
        Assert.NotNull(result);
        Assert.Equal("abc", result["id"]?.ToString());
        Assert.Null(result["extra"]);

        try
        {
            await evaluator.EvaluateAsync("getReq().Headers.Add('x', 'y');", typeof(object), context);
        }
        catch (Exception)
        {
            // Expected when the host forwards IDictionary.Add.
        }

        try
        {
            await evaluator.EvaluateAsync("getReq().Headers.Keys.Add('x');", typeof(object), context);
        }
        catch (Exception)
        {
            // Expected when Keys is a read-only collection.
        }

        Assert.Equal("abc", request.Headers["X-Request-Id"].ToString());
        Assert.False(request.Headers.ContainsKey("x"));
    }

    [Theory]
    [InlineData("203.0.113.5")]
    [InlineData("fe80::1")]
    public async Task RemoteIpAddress_ToStringWorks_AndScriptCannotChangeLiveAddress(string address)
    {
        var request = CreateRequest();
        var original = IPAddress.Parse(address);
        request.HttpContext.Connection.RemoteIpAddress = original;
        var originalBytes = original.GetAddressBytes();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var script = """
            const ip = getReq().HttpContext.Connection.RemoteIpAddress;
            const asString = ip.toString();
            try { ip.Address = 0; } catch (e) {}
            try { ip.ScopeId = 99; } catch (e) {}
            return asString;
            """;

        var asString = await evaluator.EvaluateAsync(script, typeof(string), context) as string;

        Assert.Equal(original.ToString(), asString);
        Assert.Equal(original, request.HttpContext.Connection.RemoteIpAddress);
        Assert.Equal(originalBytes, request.HttpContext.Connection.RemoteIpAddress!.GetAddressBytes());
        if (original.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            Assert.Equal(original.ScopeId, request.HttpContext.Connection.RemoteIpAddress.ScopeId);
    }

    [Fact]
    public async Task PathQueryHostRemoteIpAndUser_BehaveSensibly()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var script = """
            var r = getReq();
            return {
              pathValue: r.Path.Value,
              queryValue: r.QueryString.Value,
              hostValue: r.Host.Value,
              remoteIp: String(r.HttpContext.Connection.RemoteIpAddress),
              userName: r.HttpContext.User.Identity.Name,
              isAuthenticated: r.HttpContext.User.Identity.IsAuthenticated
            };
            """;
        var result = await evaluator.EvaluateAsync(script, typeof(object), context) as IDictionary<string, object>;
        Assert.NotNull(result);
        Assert.Equal("/widgets/1", result["pathValue"]?.ToString());
        Assert.Equal("?q=red", result["queryValue"]?.ToString());
        Assert.Equal("example.com", result["hostValue"]?.ToString());
        Assert.Equal("203.0.113.5", result["remoteIp"]?.ToString());
        Assert.Equal("alice", result["userName"]?.ToString());
        Assert.Equal(true, result["isAuthenticated"]);
    }

    [Fact]
    public async Task BlockedTypes_AreNotLiveObjects()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        context.SetVariable("Response", request.HttpContext.Response);
        context.SetVariable("Features", request.HttpContext.Features);
        context.SetVariable("Services", request.HttpContext.RequestServices);
        context.SetVariable("Config", context.ServiceProvider.GetRequiredService<IConfiguration>());
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;

        Assert.NotNull(request.HttpContext.RequestServices.GetService(typeof(object)));
        Assert.Null(await evaluator.EvaluateAsync("return getReq().HttpContext.RequestServices;", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getVariable('Response');", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getVariable('Features');", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getVariable('Services');", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getVariable('Config');", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getReq().Body;", typeof(object), context));
        Assert.Equal(request.HttpContext.TraceIdentifier, await evaluator.EvaluateAsync("return getReq().HttpContext.TraceIdentifier;", typeof(string), context));
    }

    [Fact]
    public async Task TopLevelHttpContext_IsReadOnlyView()
    {
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Ctx", request.HttpContext)
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Equal("trace-1", await evaluator.EvaluateAsync("return getCtx().TraceIdentifier;", typeof(string), context));
        Assert.Equal("alice", await evaluator.EvaluateAsync("return getCtx().User.Identity.Name;", typeof(string), context));
        Assert.Null(await evaluator.EvaluateAsync("return getCtx().RequestServices;", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getCtx().Response;", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getCtx().Features;", typeof(object), context));
    }

    [Fact]
    public async Task CustomHttpRequestSubclass_IsReadOnlyView()
    {
        var inner = CreateRequest();
        var custom = new CustomHttpRequest(inner);
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([new Variable<object>("Req", custom)]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(evaluator, context, "getReq()");
    }

    [Fact]
    public async Task RequestOnPlainObjectProperty_IsReadOnlyView()
    {
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Holder", new RequestHolder { Request = request })
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(evaluator, context, "getHolder().Request");
    }

    [Fact]
    public async Task AllowLiveHttpRequestAccess_RestoresLiveRequest_IncludingBlockedTypes()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript(options => options.AllowLiveHttpRequestAccess = true);
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<HttpRequest>("Req", request),
            new Variable<object>("Response", request.HttpContext.Response),
            new Variable<object>("Features", request.HttpContext.Features),
            new Variable<object>("Services", request.HttpContext.RequestServices),
            new Variable<object>("Config", fixture.Services.GetRequiredService<IConfiguration>())
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Equal("secret", await evaluator.EvaluateAsync("return getReq().Headers['Authorization'].toString();", typeof(string), context));
        Assert.NotNull(await evaluator.EvaluateAsync("return getResponse();", typeof(object), context));
        Assert.NotNull(await evaluator.EvaluateAsync("return getFeatures();", typeof(object), context));
        Assert.NotNull(await evaluator.EvaluateAsync("return getServices();", typeof(object), context));
        Assert.NotNull(await evaluator.EvaluateAsync("return getConfig();", typeof(object), context));
        Assert.NotNull(await evaluator.EvaluateAsync("return getReq().HttpContext.RequestServices;", typeof(object), context));
    }

    [Fact]
    public async Task AllowLiveHttpRequestAccess_DoesNotRewriteReadOnlyDictionary()
    {
        var frozen = new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?> { ["n"] = 1 });
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript(options =>
                {
                    options.AllowLiveHttpRequestAccess = true;
                    options.ConfigureEngine(engine => engine.SetValue("frozen", frozen));
                });
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync();
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        var result = await evaluator.EvaluateAsync("return frozen;", typeof(object), context);
        Assert.Same(frozen, result);
    }

    [Fact]
    public async Task AllowClrAccess_RestoresLiveRequest()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript(options => options.AllowClrAccess = true);
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<HttpRequest>("Req", request)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        var result = await evaluator.EvaluateAsync("return getReq().Headers['Authorization'].toString();", typeof(string), context);
        Assert.Equal("secret", result);
    }

    [Fact]
    public async Task AllowConfigurationAccess_KeepsRequestView_AndGetConfigReturnsValue()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript(options => options.AllowConfigurationAccess = true);
            });
        await fixture.BuildAsync();
        ((ConfigurationManager)fixture.Services.GetRequiredService<IConfiguration>())["Probe"] = "ok";
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<HttpRequest>("Req", request)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(evaluator, context, "getReq()");
        Assert.Equal("function", await evaluator.EvaluateAsync("return typeof getConfig;", typeof(string), context));
        Assert.Equal("ok", await evaluator.EvaluateAsync("return getConfig('Probe');", typeof(string), context));
    }

    [Fact]
    public async Task Liquid_ReturnsReadOnlyRequestView()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var liquid = (await _fixture.BuildAsync()).Services.GetRequiredService<ILiquidTemplateManager>();
        var method = await liquid.RenderAsync("{{ Variables.Req.Method }}", context);
        var authorization = await liquid.RenderAsync("{{ Variables.Req.Headers.Authorization }}", context);
        var allowed = await liquid.RenderAsync("{{ Variables.Req.Headers['X-Request-Id'] }}", context);
        Assert.Equal("POST", method);
        Assert.True(string.IsNullOrEmpty(authorization));
        Assert.Equal("abc", allowed);
    }

    [Fact]
    public async Task Liquid_Input_ReturnsReadOnlyRequestView()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        context.GetWorkflowExecutionContext().Input["MyInput"] = request;
        var liquid = (await _fixture.BuildAsync()).Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.Equal("POST", await liquid.RenderAsync("{{ Input.MyInput.Method }}", context));
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Input.MyInput.Headers.Authorization }}", context)));
    }

    [Fact]
    public async Task Liquid_UserPathAndRemoteAddress_BehaveSensibly()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var liquid = (await _fixture.BuildAsync()).Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.Equal("alice", await liquid.RenderAsync("{{ Variables.Req.HttpContext.User.Identity.Name }}", context));
        Assert.Equal("true", await liquid.RenderAsync("{{ Variables.Req.HttpContext.User.Identity.IsAuthenticated }}", context));
        Assert.Equal("/widgets/1", await liquid.RenderAsync("{{ Variables.Req.Path.Value }}", context));
        Assert.Equal("/widgets/1", await liquid.RenderAsync("{{ Variables.Req.Path }}", context));
        Assert.Equal("?q=red", await liquid.RenderAsync("{{ Variables.Req.QueryString.Value }}", context));
        Assert.Equal("example.com", await liquid.RenderAsync("{{ Variables.Req.Host.Value }}", context));
        Assert.Equal("203.0.113.5", await liquid.RenderAsync("{{ Variables.Req.HttpContext.Connection.RemoteIpAddress }}", context));
    }

    [Fact]
    public async Task Liquid_AllowLiveHttpRequestAccess_RestoresLiveRequest()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseLiquid(liquid => liquid.FluidOptions += options => options.AllowLiveHttpRequestAccess = true);
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<HttpRequest>("Req", request)]);
        var liquid = fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        var authorization = await liquid.RenderAsync("{{ Variables.Req.Headers.Authorization }}", context);
        Assert.Equal("secret", authorization);
    }

    [Fact]
    public async Task Liquid_AllowLiveHttpRequestAccess_WithoutHttpModule_RestoresLiveRequest()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.AddVariableType<HttpRequest>("Test");
                elsa.UseLiquid(liquid => liquid.FluidOptions += options => options.AllowLiveHttpRequestAccess = true);
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<HttpRequest>("Req", request)]);
        var liquid = fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.Equal("secret", await liquid.RenderAsync("{{ Variables.Req.Headers.Authorization }}", context));
    }

    [Fact]
    public async Task Liquid_NestedValue_UsesRequestView()
    {
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Bag", new Dictionary<string, object?> { ["inner"] = request })
        ]);
        var liquid = _fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        var method = await liquid.RenderAsync("{{ Variables.Bag.inner.Method }}", context);
        var authorization = await liquid.RenderAsync("{{ Variables.Bag.inner.Headers.Authorization }}", context);
        Assert.Equal("POST", method);
        Assert.True(string.IsNullOrEmpty(authorization));
    }

    [Fact]
    public async Task Liquid_RequestOnRegisteredObjectProperty_UsesRequestView()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.AddVariableType<RequestHolder>("Test");
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<RequestHolder>("Holder", new RequestHolder { Request = request })
        ]);
        var liquid = fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.Equal("POST", await liquid.RenderAsync("{{ Variables.Holder.Request.Method }}", context));
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Holder.Request.Headers.Authorization }}", context)));
    }

    [Fact]
    public async Task Liquid_BlockedType_IsWithheld()
    {
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Response", request.HttpContext.Response),
            new Variable<object>("Services", request.HttpContext.RequestServices)
        ]);
        var liquid = _fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Response }}", context)));
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Services }}", context)));
    }

    [Fact]
    public async Task HostWrapHandler_StillReturnsRequestView()
    {
        var request = CreateRequest();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript((JintOptions jintOptions) => jintOptions.ConfigureEngineOptions(engineOptions =>
                    engineOptions.SetWrapObjectHandler((engine, target, type) => Jint.Runtime.Interop.ObjectWrapper.Create(engine, target, type))));
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<HttpRequest>("Req", request)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await AssertIsRequestView(evaluator, context, "getReq()");
    }

    [Fact]
    public async Task SetVariable_WritesLiveRequest()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await evaluator.EvaluateAsync("setVariable('Copy', getReq());", typeof(object), context);
        Assert.Same(request, context.GetVariable<HttpRequest>("Copy"));
    }

    [Fact]
    public async Task EvaluatorResult_MapsSnapshotBackToLiveRequest()
    {
        var request = CreateRequest();
        var context = await CreateContextAsync(request);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var result = await evaluator.EvaluateAsync("return getReq();", typeof(object), context);
        Assert.Same(request, result);
    }

    [Fact]
    public void ShellHttpFeature_RegistersMapper()
    {
        var services = new ServiceCollection();
        new Elsa.Http.ShellFeatures.HttpFeature().ConfigureServices(services);
        Assert.Contains(services, d => d.ImplementationType?.Name == "HttpRequestJavaScriptMapper");
        Assert.Contains(services, d => d.ImplementationType?.Name == "HttpRequestLiquidMapper");
    }

    [Fact]
    public void ShellHttpJavaScriptFeature_RegistersTypeDefinitionProvider()
    {
        var services = new ServiceCollection();
        new Elsa.Http.ShellFeatures.HttpJavaScriptFeature().ConfigureServices(services);
        Assert.Contains(services, d => d.ImplementationType?.Name == "HttpRequestScriptTypeDefinitionProvider");
    }

    [Fact]
    public void ShellJavaScriptFeature_BindsAllowLiveHttpRequestAccess()
    {
        var services = new ServiceCollection();
        var feature = new Elsa.Expressions.JavaScript.ShellFeatures.JavaScriptFeature
        {
            AllowLiveHttpRequestAccess = true
        };
        feature.ConfigureServices(services);
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<JintOptions>>().Value;
        Assert.True(options.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public void ShellLiquidFeature_BindsAllowLiveHttpRequestAccess()
    {
        var services = new ServiceCollection();
        var feature = new Elsa.Expressions.Liquid.ShellFeatures.LiquidFeature
        {
            AllowLiveHttpRequestAccess = true
        };
        feature.ConfigureServices(services);
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<Elsa.Expressions.Liquid.Options.FluidOptions>>().Value;
        Assert.True(options.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public void OneKeyConfigurationBind_SetsLiquidAllowLiveHttpRequestAccess()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.Configure<Elsa.Expressions.Liquid.Options.FluidOptions>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowLiveHttpRequestAccess"] = "true" })
            .Build());
        Assert.True(services.BuildServiceProvider().GetRequiredService<IOptions<Elsa.Expressions.Liquid.Options.FluidOptions>>().Value.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public void OneKeyConfigurationBind_AbsentKeyLeavesLiquidAllowLiveHttpRequestAccessDefault()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.Configure<Elsa.Expressions.Liquid.Options.FluidOptions>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowLiveHttpRequestAccess"] = null })
            .Build());
        Assert.False(services.BuildServiceProvider().GetRequiredService<IOptions<Elsa.Expressions.Liquid.Options.FluidOptions>>().Value.AllowLiveHttpRequestAccess);
    }

    [Fact]
    public async Task ByteArrayResult_PassesThroughUnchanged_WithAndWithoutViewInSameEvaluation()
    {
        var bytes = new byte[] { 9, 8, 7 };
        var request = CreateRequest();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<HttpRequest>("Req", request),
            new Variable<byte[]>("Bytes", bytes)
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();

        var withoutView = await evaluator.EvaluateAsync("return getBytes();", typeof(object), context);
        Assert.Same(bytes, withoutView);

        var withView = await evaluator.EvaluateAsync("getReq(); return getBytes();", typeof(object), context);
        Assert.Same(bytes, withView);

        var nested = await evaluator.EvaluateAsync("return [getReq(), getBytes()];", typeof(object), context);
        var list = Assert.IsAssignableFrom<IList>(nested);
        Assert.Same(request, list[0]);
        Assert.Same(bytes, list[1]);
    }

    [Fact]
    public async Task TypeDefinitions_EmitHttpRequestView_AndVariableResolvesToIt()
    {
        await _fixture.BuildAsync();
        var workflow = new Workflow
        {
            Variables = { new Variable<HttpRequest>("Req", default!) { Id = "req" } }
        };
        var workflowGraphBuilder = _fixture.Services.GetRequiredService<IWorkflowGraphBuilder>();
        var workflowGraph = await workflowGraphBuilder.BuildAsync(workflow);
        var typeDefinitionContext = new Elsa.Expressions.JavaScript.TypeDefinitions.Models.TypeDefinitionContext(workflowGraph, null, null, CancellationToken.None);
        var typeDefinitionService = _fixture.Services.GetRequiredService<Elsa.Expressions.JavaScript.TypeDefinitions.Contracts.ITypeDefinitionService>();
        var typeDefinitions = await typeDefinitionService.GenerateTypeDefinitionsAsync(typeDefinitionContext);

        Assert.Contains("declare class HttpRequest {", typeDefinitions);
        Assert.Contains("Method: string;", typeDefinitions);
        Assert.DoesNotContain("Body:", typeDefinitions);
        Assert.DoesNotContain("Cookies:", typeDefinitions);
        Assert.DoesNotContain("Form:", typeDefinitions);
        Assert.Contains("declare class HttpRequestStringDictionary {", typeDefinitions);
        Assert.Contains("Req: HttpRequest;", typeDefinitions);
        Assert.Contains("RemoteIpAddress: string;", typeDefinitions);
    }

    private static async Task AssertIsRequestView(
        IJavaScriptEvaluator evaluator,
        ExpressionExecutionContext context,
        string getter,
        ExpressionEvaluatorOptions? options = null)
    {
        var method = await evaluator.EvaluateAsync($"return ({getter}).Method;", typeof(string), context, options);
        Assert.Equal("POST", method);
        var authorization = await evaluator.EvaluateAsync($"return ({getter}).Headers['Authorization'];", typeof(object), context, options);
        Assert.Null(authorization);
        var body = await evaluator.EvaluateAsync($"return ({getter}).Body;", typeof(object), context, options);
        Assert.Null(body);
    }

    private async Task<(ExpressionExecutionContext context, ExpressionEvaluatorOptions? options)> CreateRouteContextAsync(HttpRequest request, string getter)
    {
        await _fixture.BuildAsync();
        ExpressionEvaluatorOptions? options = null;
        ExpressionExecutionContext context;

        if (getter == "getArg()")
        {
            context = await CreateContextAsync();
            options = new ExpressionEvaluatorOptions { Arguments = { ["Arg"] = request } };
            return (context, options);
        }

        if (getter is "getInput('MyInput')" or "getMyInput()")
        {
            context = await CreateContextAsync(request);
            var workflow = context.GetWorkflowExecutionContext().Workflow;
            if (workflow.Inputs.All(i => i.Name != "MyInput"))
                workflow.Inputs.Add(new InputDefinition { Name = "MyInput", Type = typeof(HttpRequest) });
            context.GetWorkflowExecutionContext().Input["MyInput"] = request;
            return (context, options);
        }

        if (getter == "getLastResult()")
        {
            context = await CreateContextAsync(request);
            var workflowExecutionContext = context.GetWorkflowExecutionContext();
            var lastResultKey = typeof(WorkflowExecutionContext)
                .GetField("LastActivityResultKey", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null)!;
            workflowExecutionContext.TransientProperties[lastResultKey] = request;
            return (context, options);
        }

        context = await CreateContextAsync(request);
        return (context, options);
    }

    private async Task<(ExpressionExecutionContext context, IJavaScriptEvaluator evaluator)> CreateProducerOutputContextAsync(HttpRequest request)
    {
        await _fixture.BuildAsync();
        var producer = new RunJavaScript { Id = "Producer", Name = "Producer", Script = new("return 1;") };
        var workflow = new Workflow
        {
            Root = producer,
            Variables = { new Variable<HttpRequest>("Req", request) }
        };
        var graph = await _fixture.Services.GetRequiredService<IWorkflowGraphBuilder>().BuildAsync(workflow);
        var workflowExecutionContext = await WorkflowExecutionContext.CreateAsync(
            _fixture.Services, graph, $"test-{Guid.NewGuid()}", CancellationToken.None);
        var workflowContext = await workflowExecutionContext.CreateActivityExecutionContextAsync(workflow);
        var producerContext = await workflowExecutionContext.CreateActivityExecutionContextAsync(
            producer, new ActivityInvocationOptions { Owner = workflowContext });
        request.HttpContext.RequestServices ??= _fixture.Services;
        workflow.Variables.Single(v => v.Name == "Req").Set(workflowContext.ExpressionExecutionContext, request);
        workflowExecutionContext.GetActivityOutputRegister().Record(producerContext, request);
        return (producerContext.ExpressionExecutionContext, _fixture.Services.GetRequiredService<IJavaScriptEvaluator>());
    }

    private async Task<(IJavaScriptEvaluator evaluator, IServiceProvider services)> BuiltEvaluatorAsync()
    {
        await _fixture.BuildAsync();
        return (_fixture.Services.GetRequiredService<IJavaScriptEvaluator>(), _fixture.Services);
    }

    private async Task<ExpressionExecutionContext> CreateContextAsync(HttpRequest? request = null)
    {
        await _fixture.BuildAsync();
        Variable[]? variables = request is null
            ? [new Variable<object>("Copy", default!)]
            : [new Variable<HttpRequest>("Req", request), new Variable<object>("Copy", default!)];
        return await _fixture.CreateExpressionExecutionContextAsync(variables);
    }

    private static HttpRequest CreateRequest()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.RequestServices = new ServiceCollection().AddSingleton<object>(new object()).BuildServiceProvider();
        httpContext.TraceIdentifier = "trace-1";
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.5");
        httpContext.Connection.RemotePort = 54321;
        httpContext.Request.Method = "POST";
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("example.com");
        httpContext.Request.Path = "/widgets/1";
        httpContext.Request.QueryString = new QueryString("?q=red");
        httpContext.Request.ContentType = "application/json";
        httpContext.Request.Headers.Authorization = "secret";
        httpContext.Request.Headers.Cookie = "secret";
        httpContext.Request.Headers["X-Request-Id"] = "abc";
        httpContext.Request.RouteValues["id"] = "1";
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(ClaimTypes.Name, "alice"));
        httpContext.User = new ClaimsPrincipal(identity);
        return httpContext.Request;
    }

    private sealed class CustomHttpRequest : HttpRequest
    {
        private readonly HttpRequest _inner;

        public CustomHttpRequest(HttpRequest inner) => _inner = inner;

        public override HttpContext HttpContext => _inner.HttpContext;
        public override string Method { get => _inner.Method; set => _inner.Method = value; }
        public override string Scheme { get => _inner.Scheme; set => _inner.Scheme = value; }
        public override bool IsHttps { get => _inner.IsHttps; set => _inner.IsHttps = value; }
        public override HostString Host { get => _inner.Host; set => _inner.Host = value; }
        public override PathString PathBase { get => _inner.PathBase; set => _inner.PathBase = value; }
        public override PathString Path { get => _inner.Path; set => _inner.Path = value; }
        public override QueryString QueryString { get => _inner.QueryString; set => _inner.QueryString = value; }
        public override IQueryCollection Query { get => _inner.Query; set => _inner.Query = value; }
        public override string Protocol { get => _inner.Protocol; set => _inner.Protocol = value; }
        public override IHeaderDictionary Headers => _inner.Headers;
        public override IRequestCookieCollection Cookies { get => _inner.Cookies; set => _inner.Cookies = value; }
        public override long? ContentLength { get => _inner.ContentLength; set => _inner.ContentLength = value; }
        public override string? ContentType { get => _inner.ContentType; set => _inner.ContentType = value; }
        public override Stream Body { get => _inner.Body; set => _inner.Body = value; }
        public override bool HasFormContentType => _inner.HasFormContentType;
        public override IFormCollection Form { get => _inner.Form; set => _inner.Form = value; }
        public override Task<IFormCollection> ReadFormAsync(CancellationToken cancellationToken = default) => _inner.ReadFormAsync(cancellationToken);
    }

    public sealed class RequestHolder
    {
        public HttpRequest Request { get; set; } = default!;
    }
}
