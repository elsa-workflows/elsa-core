// @vitest-environment jsdom
import { act, type ReactNode } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { studioI18n } from "@elsa-workflows/react-studio-sdk/localization";
import { CreateWorkflowDialog } from "./create-workflow-dialog";

const { isNameUnique, save, push } = vi.hoisted(() => ({ isNameUnique: vi.fn(), save: vi.fn(), push: vi.fn() }));
vi.mock("@elsa-workflows/react-studio-api-client/react", () => ({
  useQueryScope: () => "account-scope",
  useElsaClient: () => ({ workflowDefinitions: { isNameUnique, save } }),
}));
vi.mock("@elsa-workflows/react-studio-sdk/navigation/index", () => ({ useRouter: () => ({ push }) }));
vi.mock("@elsa-workflows/react-studio-ui/dialog", () => {
  const Part = ({ children }: { children?: ReactNode }) => <div>{children}</div>;
  return { Dialog: Part, DialogContent: Part, DialogDescription: Part, DialogFooter: Part, DialogHeader: Part, DialogTitle: Part };
});

Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
const container = document.body.appendChild(document.createElement("div"));
const root = createRoot(container);
const warning = "A workflow with this name already exists.";
let queryClient: QueryClient;

const input = () => container.querySelector<HTMLInputElement>("#wf-name")!;
const createButton = () => container.querySelector<HTMLButtonElement>('button[type="submit"]')!;
const type = (value: string) => act(() => {
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input(), value);
  input().dispatchEvent(new Event("input", { bubbles: true }));
});
const render = (open: boolean) => act(() => root.render(<QueryClientProvider client={queryClient}><CreateWorkflowDialog open={open} onOpenChange={() => {}} /></QueryClientProvider>));
const settle = async () => {
  await act(() => vi.advanceTimersByTimeAsync(500)); // the typing pause
  await act(() => vi.advanceTimersByTimeAsync(10)); // the response
};

beforeEach(async () => {
  vi.useFakeTimers();
  queryClient = new QueryClient();
  isNameUnique.mockImplementation(async (name: string) => ({ isUnique: name !== "QA hello" }));
  save.mockResolvedValue({ workflowDefinition: { definitionId: "created" } });
  await render(true);
});
afterEach(async () => {
  await act(() => root.render(null));
  queryClient.clear();
  vi.useRealTimers();
  vi.resetAllMocks();
  await studioI18n.changeLanguage("en");
});

it("warns about a name that is already in use, and still allows creating the workflow", async () => {
  await type("  QA hello ");
  await settle();
  expect(isNameUnique).toHaveBeenCalledExactlyOnceWith("QA hello");
  expect(container.querySelector('[role="status"]')?.textContent).toBe(warning);
  expect(input().getAttribute("aria-describedby")).toBe(container.querySelector('[role="status"]')!.id);

  await act(() => studioI18n.changeLanguage("nl"));
  expect(container.textContent).toContain("Er bestaat al een werkstroom met deze naam.");

  expect(createButton().disabled).toBe(false);
  await act(async () => createButton().click());
  expect(save).toHaveBeenCalledOnce();
  expect(save.mock.calls[0][0].model.name).toBe("QA hello");
});

it("checks once typing pauses and clears the warning as soon as the name changes", async () => {
  await type("QA");
  await type("QA hello");
  await settle();
  expect(isNameUnique.mock.calls).toEqual([["QA hello"]]);
  expect(container.textContent).toContain(warning);

  await type("QA hello 2");
  expect(container.textContent).not.toContain(warning);
  await settle();
  expect(isNameUnique).toHaveBeenLastCalledWith("QA hello 2");
  expect(container.textContent).not.toContain(warning);
});

it("does not warn about the workflow it is creating", async () => {
  await type("Order notice");
  await settle();
  isNameUnique.mockResolvedValue({ isUnique: false });
  await act(async () => createButton().click());
  await settle();
  expect(push).toHaveBeenCalledOnce();
  expect(isNameUnique).toHaveBeenCalledOnce();
});

it("does not check a blank name", async () => {
  await type("   ");
  await settle();
  expect(isNameUnique).not.toHaveBeenCalled();
});

it("does not warn or block creation when the check fails", async () => {
  isNameUnique.mockRejectedValue(new Error("Forbidden"));
  await type("QA hello");
  await settle();
  expect(isNameUnique).toHaveBeenCalledOnce();
  expect(container.querySelector('[role="status"]')).toBeNull();
  expect(createButton().disabled).toBe(false);
});

it("does not repeat an earlier warning when a later check of the same name fails", async () => {
  await type("QA hello");
  await settle();
  expect(container.textContent).toContain(warning);

  await render(false);
  isNameUnique.mockRejectedValue(new Error("Unavailable"));
  await render(true);
  await settle();
  expect(isNameUnique).toHaveBeenCalledTimes(2);
  expect(container.textContent).not.toContain(warning);
});

it("does not warn when the check answers while the workflow is being saved", async () => {
  let answer!: (result: { isUnique: boolean }) => void;
  isNameUnique.mockReturnValue(new Promise((resolve) => { answer = resolve; }));
  save.mockReturnValue(new Promise(() => {}));
  await type("Order notice");
  await settle();
  await act(async () => createButton().click());
  await act(async () => answer({ isUnique: false }));
  await settle();
  expect(save).toHaveBeenCalledOnce();
  expect(container.textContent).not.toContain(warning);
});
