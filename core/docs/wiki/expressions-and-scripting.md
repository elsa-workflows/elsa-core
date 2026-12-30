# Expressions And Scripting

Expressions let workflow inputs be dynamic. The base expression feature provides evaluator infrastructure; language modules add concrete evaluators, descriptors, activities, and type/function definitions.

## Base Expressions

[ExpressionsFeature](../../src/modules/Elsa.Expressions/Features/ExpressionsFeature.cs) registers:

- `IExpressionEvaluator`
- `IWellKnownTypeRegistry`

The base project is [Elsa.Expressions](../../src/modules/Elsa.Expressions). It is intentionally small and does not own language-specific runtime behavior.

## Language Modules

| Module | Feature | Evaluator | Notes |
| --- | --- | --- | --- |
| [Elsa.Expressions.JavaScript](../../src/modules/Elsa.Expressions.JavaScript) | [JavaScriptFeature](../../src/modules/Elsa.Expressions.JavaScript/Features/JavaScriptFeature.cs) | Jint-backed `IJavaScriptEvaluator` | Adds type definitions, function definitions, `RunJavaScript`, and FastEndpoints assembly. |
| [Elsa.Expressions.CSharp](../../src/modules/Elsa.Expressions.CSharp) | [CSharpFeature](../../src/modules/Elsa.Expressions.CSharp/Features/CSharpFeature.cs) | Roslyn scripting-backed `ICSharpEvaluator` | Adds `RunCSharp`, descriptors, and C# options. |
| [Elsa.Expressions.Python](../../src/modules/Elsa.Expressions.Python) | [PythonFeature](../../src/modules/Elsa.Expressions.Python/Features/PythonFeature.cs) | pythonnet-backed `IPythonEvaluator` | Registers `PythonGlobalInterpreterManager` as a hosted service. |
| [Elsa.Expressions.Liquid](../../src/modules/Elsa.Expressions.Liquid) | [LiquidFeature](../../src/modules/Elsa.Expressions.Liquid/Features/LiquidFeature.cs) | Fluid-backed Liquid manager | Adds Liquid filters and parser services. |

## JavaScript

JavaScript is the richest expression module. It registers:

- `IJavaScriptEvaluator`
- `ITypeDefinitionService`
- type describers and type definition renderers
- function definition providers
- variable definition providers
- `RunJavaScript` activity
- TypeScript definition support
- expression descriptors for Studio

Configuration example from [Elsa.Server.Web/Program.cs](../../src/apps/Elsa.Server.Web/Program.cs):

```csharp
elsa.UseJavaScript(options =>
{
    options.AllowClrAccess = true;
    options.ConfigureEngine(engine =>
    {
        engine.Execute("function greet(name) { return `Hello ${name}!`; }");
    });
});
```

By default the evaluator applies a 30-second execution timeout and Jint's native stack-overflow guard, so a runaway loop or unbounded recursion fails the expression instead of occupying the thread forever or ending the host process. [JintOptions](../../src/modules/Elsa.Expressions.JavaScript/Options/JintOptions.cs) also exposes opt-in statement, memory and recursion-count limits.

### HTTP request view

JavaScript expressions that read an inbound HTTP request receive a read-only view of that request by default. Method, path, host, query, route values, and non-credential headers are available. Body, form, cookies, features, request services, and the live response are not on the view — use `ParsedContent`, `Files`, and `WriteHttpResponse` instead.

C# activity code, Variable/Input/Output expressions, and C# or Python scripts still receive the live `HttpRequest`. The live object gives broad access to the server. Turn live request access on for JavaScript only when every workflow author is trusted with that object.

Opt in from code, configuration, or a shell feature:

```csharp
elsa.UseJavaScript(options => options.AllowLiveHttpRequestAccess = true);
```

- Configuration: `JavaScript:AllowLiveHttpRequestAccess` (env `JavaScript__AllowLiveHttpRequestAccess`) is read by the bundled server hosts (`Elsa.Server.Web` and the `apps/` images). Custom hosts and projects created from the templates set `JintOptions.AllowLiveHttpRequestAccess` in code.
- Shell: JavaScript Expressions → Allow Live HTTP Request Access

`AllowClrAccess=true` also keeps the live request. `AllowConfigurationAccess` does not.

The view differs from the live request in a few ways: credential headers are omitted; cookies are unavailable; claims and `IsInRole` are unavailable (only `User.Identity.Name` and `IsAuthenticated`); header and query values are strings instead of `StringValues`, so multiple values are comma-joined and `.Count` or `[0]` now act on a string; `HttpContext.Connection.RemoteIpAddress` is a string (`IPAddress.ToString()`), not a live `IPAddress`, and scripts can still call `.toString()`; missing keys return null. `IServiceProvider` and `IConfiguration` no longer reach scripts by default.

### DataSet view

JavaScript expressions that read a `System.Data.DataSet` (including `SqlQuery` results) receive a read-only view by default. Tables, rows, columns, `Select`, `Compute`, `DefaultView`, `GetXml`, and `GetXmlSchema` are available. File and stream I/O, mutation, relations, `GetChanges`, and `DataType` as a `System.Type` are not.

C# activity code and C# or Python scripts still receive the live DataSet. Turn live DataSet access on for JavaScript only when every workflow author is trusted with that object.

```csharp
elsa.UseJavaScript(options => options.AllowLiveDataSetAccess = true);
```

- Configuration: `JavaScript:AllowLiveDataSetAccess` (env `JavaScript__AllowLiveDataSetAccess`) is read by `Elsa.Server.Web`. Custom hosts set `JintOptions.AllowLiveDataSetAccess` in code.
- Shell: JavaScript Expressions → Allow Live DataSet Access

`AllowClrAccess=true` also keeps the live object. Independent of `AllowLiveHttpRequestAccess` and `AllowConfigurationAccess`.

Additional JavaScript libraries are in [Elsa.Expressions.JavaScript.Libraries](../../src/modules/Elsa.Expressions.JavaScript.Libraries), including Lodash, Lodash FP, and Moment feature packages.

## CSharp

[CSharpFeature](../../src/modules/Elsa.Expressions.CSharp/Features/CSharpFeature.cs) registers C# descriptors and `ICSharpEvaluator`, then adds activities from its assembly. The reference server demonstrates configuring wrappers and appending helper scripts:

```csharp
elsa.UseCSharp(options =>
{
    options.AllowHostCodeExecution = true;
    options.DisableWrappers = disableVariableWrappers;
    options.AppendScript("string Greet(string name) => $\"Hello {name}!\";");
});
```

Roslyn C# scripting is privileged host-code execution, not a sandbox. Hosts must explicitly set `CSharpOptions.AllowHostCodeExecution` to `true` before C# expressions or `RunCSharp` can be authored or executed. That switch is the whole control: there is no per-caller permission, because a workflow runs under the server's authority rather than the caller's, so gating the caller never constrained what a script could do. Any author who may write workflow definitions may use C# where the switch is on. If only some of your authors are trusted with host code, give the others a host with the switch off — see [#7975](https://github.com/elsa-workflows/elsa-core/issues/7975).

## Python

[PythonFeature](../../src/modules/Elsa.Expressions.Python/Features/PythonFeature.cs) registers pythonnet-based evaluation and configures `PythonGlobalInterpreterManager` as a hosted service. Python.NET execution is privileged host-code execution, not a sandbox. Python code can access host process capabilities through pythonnet and must only be enabled for trusted workflow authors.

Hosts must explicitly set `PythonOptions.AllowHostCodeExecution` to `true` before Python expressions or `RunPython` can be authored or executed. As with C#, that switch is the whole control and there is no per-caller permission; the switches are independent, so Python can be enabled while C# stays off. Hosts must also configure the Python DLL path or set `PYTHONNET_PYDLL`.

The reference server binds `Scripting:Python` configuration in [Program.cs](../../src/apps/Elsa.Server.Web/Program.cs).

Python.NET hardening is part of the broader script execution security tracking in [#7096](https://github.com/elsa-workflows/elsa-core/issues/7096).

## Liquid

[LiquidFeature](../../src/modules/Elsa.Expressions.Liquid/Features/LiquidFeature.cs) registers Fluid options, parser services, expression descriptors, and built-in filters:

- array filters
- string filters
- number filters
- miscellaneous filters
- `base64`
- `keys`

The reference server configures the Fluid encoder to `HtmlEncoder.Default`.

Liquid templates use the same read-only HTTP request view by default. Opt in with `FluidOptions.AllowLiveHttpRequestAccess` in code, or the Liquid shell setting. `Liquid:AllowLiveHttpRequestAccess` (env `Liquid__AllowLiveHttpRequestAccess`) is read by the bundled server hosts that enable Liquid. Custom hosts and projects created from the templates set the option in code. The live object gives broad access to the server. `AllowConfigurationAccess` does not keep the live request.

## Expression Descriptors

Expression descriptors let Studio know which expression languages are available and how to present them. Providers are registered by language features, for example:

- `JavaScriptExpressionDescriptorProvider`
- `CSharpExpressionDescriptorProvider`
- `PythonExpressionDescriptorProvider`
- `LiquidExpressionDescriptorProvider`

The API exposes descriptors under `/elsa/api/descriptors/expression-descriptors`.

## Type Aliases

Expression modules and activity modules register type aliases through `ExpressionOptions`. HTTP, for example, adds aliases such as `HttpRequest`, `HttpResponse`, `RouteData`, `FormFile`, and `Downloadable` in [HttpFeature](../../src/modules/Elsa.Http/Features/HttpFeature.cs).

## ElsaScript Relationship

ElsaScript does not replace expression languages. It uses Elsa's expression providers through language prefixes such as `js =>`, `cs =>`, `py =>`, and `liquid =>`. See [ElsaScript README](../../src/modules/Elsa.Dsl.ElsaScript/README.md).

## Testing

Expression tests are split by concern:

- [test/unit/Elsa.Expressions.UnitTests](../../test/unit/Elsa.Expressions.UnitTests)
- [test/integration/Elsa.JavaScript.IntegrationTests](../../test/integration/Elsa.JavaScript.IntegrationTests)
- [test/integration/Elsa.Dsl.ElsaScript.IntegrationTests](../../test/integration/Elsa.Dsl.ElsaScript.IntegrationTests)
- workflow integration tests under [test/integration/Elsa.Workflows.IntegrationTests/Evaluation](../../test/integration/Elsa.Workflows.IntegrationTests/Evaluation)

Prefer unit tests for parser/evaluator behavior and integration tests when expression evaluation interacts with workflow variables, activity outputs, or designer descriptors.
