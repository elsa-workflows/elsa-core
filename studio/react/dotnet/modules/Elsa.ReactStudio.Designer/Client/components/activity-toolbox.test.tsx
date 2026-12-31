// @vitest-environment jsdom
import { act, type ReactNode } from "react";
import { createRoot } from "react-dom/client";
import { afterEach, expect, it, vi } from "vitest";
import { ActivityToolbox } from "./activity-toolbox";

const { designer } = vi.hoisted(() => {
  const activity = (displayName: string, category: string) => ({ typeName: `Elsa.${displayName}`, version: 1, name: displayName, displayName, category, kind: "Action", inputs: [], outputs: [], ports: [] });
  return { designer: { registry: { browsable: [activity("WriteLine", "Console"), activity("SetVariable", "Primitives")] }, store: {} } };
});
vi.mock("@xyflow/react", () => ({ useReactFlow: () => ({}) }));
vi.mock("@elsa-workflows/react-studio-sdk/designer/context", () => ({ useDesigner: () => designer }));
vi.mock("./activity-icon", () => ({ ActivityIcon: () => null }));
vi.mock("@elsa-workflows/react-studio-ui/tooltip", () => {
  const Part = ({ children }: { children?: ReactNode }) => <div>{children}</div>;
  return { Tooltip: Part, TooltipTrigger: Part, TooltipContent: () => null };
});

Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
const container = document.body.appendChild(document.createElement("div"));
const root = createRoot(container);
afterEach(async () => { await act(() => root.render(null)); });

const category = (name: string) => [...container.querySelectorAll("button")].find((button) => button.textContent?.startsWith(name))!;

it("opens with the Primitives category expanded and the others collapsed", async () => {
  await act(() => root.render(<ActivityToolbox />));
  expect(container.textContent).toContain("SetVariable");
  expect(container.textContent).not.toContain("WriteLine");

  await act(() => category("Primitives").click());
  await act(() => category("Console").click());
  expect(container.textContent).not.toContain("SetVariable");
  expect(container.textContent).toContain("WriteLine");
});
