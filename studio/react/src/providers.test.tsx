// @vitest-environment jsdom
import { act, type ReactNode } from "react";
import { createRoot } from "react-dom/client";
import { afterEach, expect, it, vi } from "vitest";
import { studioConfigSchema } from "@elsa-workflows/react-studio-sdk/config";
import { isolateModuleComponent } from "@elsa-workflows/react-studio-sdk/module-boundary";
import type { StudioModule } from "@elsa-workflows/react-studio-sdk";
import { studioI18n } from "@elsa-workflows/react-studio-sdk/localization";
import { ConfirmProvider } from "@elsa-workflows/react-studio-ui/common/confirm-dialog";
import { AlterationDialogHost } from "../dotnet/modules/Elsa.ReactStudio.Alterations/Client/components/alteration-dialog-host";
import { useAlterationDialogs } from "../dotnet/modules/Elsa.ReactStudio.Alterations/Client/dialog-store";
import { Providers } from "./providers";

vi.mock("next-themes", () => ({
  ThemeProvider: ({ children }: { children: ReactNode }) => children,
  useTheme: () => ({ theme: "light" }),
}));
const { mutateAsync } = vi.hoisted(() => ({ mutateAsync: vi.fn() }));
vi.mock("../dotnet/modules/Elsa.ReactStudio.Alterations/Client/hooks", () => {
  const mutation = () => ({ isPending: false, mutateAsync, error: null });
  return { useRunAlterations: mutation, useSubmitAlterationPlan: mutation, useRetryWorkflows: mutation };
});
vi.mock("@elsa-workflows/react-studio-ui/dialog", () => {
  const Part = ({ children }: { children?: ReactNode }) => <div>{children}</div>;
  return {
    Dialog: ({ open, children }: { open: boolean; children: ReactNode }) => (open ? <div>{children}</div> : null),
    DialogContent: Part, DialogDescription: Part, DialogFooter: Part, DialogHeader: Part, DialogTitle: Part,
  };
});
vi.mock("@elsa-workflows/react-studio-ui/tabs", () => {
  const Part = ({ children }: { children?: ReactNode }) => <div>{children}</div>;
  return { Tabs: Part, TabsContent: Part, TabsList: Part, TabsTrigger: Part };
});
vi.mock("@elsa-workflows/react-studio-ui/common/simple-select", () => ({
  SimpleSelect: ({ value, onChange, options }: { value: string; onChange: (value: string) => void; options: { value: string; label: string }[] }) =>
    <select value={value} onChange={event => onChange(event.target.value)}>{options.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}</select>,
}));

Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
const container = document.body.appendChild(document.createElement("div"));
const root = createRoot(container);

afterEach(async () => {
  await act(() => root.render(null));
  useAlterationDialogs.getState().close();
  mutateAsync.mockReset();
  await studioI18n.changeLanguage("en");
});

/**
 * Mirrors main.tsx: Providers wrap module providers around the shell. AppShell owns
 * ConfirmProvider, so a module-hosted dialog is outside that provider unless Providers
 * also supplies ConfirmProvider around the module tree.
 */
function AppShell({ children }: { children: ReactNode }) {
  return <ConfirmProvider>{children}</ConfirmProvider>;
}

it("opens the Alter dialog from a module provider wrapped the way the app mounts it", async () => {
  const config = studioConfigSchema.parse({
    servers: [{ name: "Test", url: "https://elsa.example.invalid/api" }],
    auth: { provider: "none" },
  });
  const Host = isolateModuleComponent(AlterationDialogHost, "alterations", "provider", () => {}, true);
  const modules: StudioModule[] = [{ id: "alterations", name: "Alterations", Provider: Host }];
  await act(() => root.render(
    <Providers config={config} modules={modules}>
      <AppShell>
        <button type="button" onClick={() => useAlterationDialogs.getState().openAlter([{ workflowInstanceId: "wf-1", name: "Order" }])}>Alter</button>
      </AppShell>
    </Providers>,
  ));
  await act(() => [...container.querySelectorAll("button")].find(button => button.textContent === "Alter")!.click());
  expect(container.textContent).not.toContain("Module alterations could not render provider.");
  expect(container.textContent).toContain("Alter workflow instance");
  expect(container.textContent).toContain("wf-1");
});
