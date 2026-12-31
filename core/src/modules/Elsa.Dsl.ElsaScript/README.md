# ElsaScript

ElsaScript is an experimental, JavaScript-inspired text format for Elsa 3 workflows. `ElsaScriptParser`, built on [Parlot](https://github.com/sebastienros/parlot), turns source text into an AST. `ElsaScriptCompiler` turns that AST into a `Workflow`.

## Example

```
use expressions js;

workflow OrderGreeting(DisplayName: "Order greeting", Version: 2) {
  var customer = "Ada";
  const orders = ["A-1", "A-2"];

  WriteLine(Text: "Processing orders");

  foreach (var order in orders) {
    WriteLine(js => `Order ${variables.order} for ${variables.customer}`);
  }

  for (var i = 1 through 3) WriteLine(=> `Attempt ${variables.i}`);

  flowchart {
    start: WriteLine("Start");
    finish: WriteLine("Finish");
    entry start;
    start -> finish;
  }
}
```

- A source file contains one workflow. Without the `workflow` keyword, the statements form a workflow named `DefaultWorkflow`.
- `var` and `const` both declare a workflow variable. Its initial value must be a literal or an array of literals.
- Activities are resolved from the activity registry. Arguments are positional (matched to a constructor) or named (matched to a property).
- `js =>`, `cs =>`, `py =>` and `liquid =>` select the expression language. A bare `=>` uses the language set by `use expressions`, which defaults to JavaScript. The language's own module must be enabled. An expression runs to the closing parenthesis, so it must be the last argument.
- `for` takes `to` (exclusive) or `through` (inclusive), and an optional `step`.
- In a flowchart, `source.Outcome -> target` connects a specific outcome.
- `listen` before an activity lets it start the workflow, for example `listen HttpEndpoint("/orders");`.

`if`, `while` and `switch` statements are not supported.

## Registration

Call `UseElsaScript` when you configure Elsa:

```csharp
services.AddElsa(elsa => elsa.UseElsaScript());
```

In a shell-based host, enable [`ElsaScriptFeature`](ShellFeatures/ElsaScriptFeature.cs) instead.

Both register `IElsaScriptParser`, `IElsaScriptCompiler` and a workflow materializer named `ElsaScript`. The materializer compiles the `OriginalSource` of workflow definitions whose `MaterializerName` is `ElsaScript`.

To load `.elsa` files from blob storage, use [`Elsa.WorkflowProviders.BlobStorage.ElsaScript`](../Elsa.WorkflowProviders.BlobStorage.ElsaScript).

## Tests

Parser, compiler and materializer tests are in [`Elsa.Dsl.ElsaScript.IntegrationTests`](../../../test/integration/Elsa.Dsl.ElsaScript.IntegrationTests). Run them from the repository root with `bash run-dsl-tests.sh`.
