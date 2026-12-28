// @vitest-environment jsdom
import { act } from "react";
import { createRoot } from "react-dom/client";
import { afterEach, expect, it, vi } from "vitest";
import type { InputDescriptor } from "@elsa-workflows/react-studio-api-client/types/descriptors";
import { ExpressionEditor } from "./expression-editor";

vi.mock("./expression-code-editor", () => ({ ExpressionCodeEditor: () => null }));
vi.mock("./editors/binding-picker", () => ({ BindingPicker: () => null }));

Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
const container = document.body.appendChild(document.createElement("div"));
const root = createRoot(container);
afterEach(async () => { await act(() => root.render(null)); });

const descriptor = { name: "Text", typeName: "String", isWrapped: true, defaultSyntax: "Literal" } as InputDescriptor;

it.each([
  ["Literal", "Literal", "Literal"],
  ["CSharp", "Literal", "C#"],
  ["Variable", "Literal", "Variable"],
  ["Object", "Object", "JSON"],
] as const)("shows the %s syntax by name", async (type, literalSyntax, label) => {
  await act(() => root.render(
    <ExpressionEditor descriptor={descriptor} value={{ typeName: "String", expression: { type, value: "" } }} onChange={() => {}} syntaxes={[literalSyntax, "CSharp", "Variable"]} literalSyntax={literalSyntax}>
      {() => null}
    </ExpressionEditor>,
  ));

  const switcher = container.querySelector("button")!;
  expect(switcher.textContent).toBe(label);
  expect(switcher.getAttribute("aria-label")).toBe(`Syntax: ${label}`);
});
