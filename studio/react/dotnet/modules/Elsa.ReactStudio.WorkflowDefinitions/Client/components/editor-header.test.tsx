// @vitest-environment jsdom
import { act, type ReactNode } from "react";
import { createRoot } from "react-dom/client";
import { afterEach, expect, it, vi } from "vitest";
import { studioI18n } from "@elsa-workflows/react-studio-sdk/localization";
import { EditorHeader, type EditorHeaderProps } from "./editor-header";

vi.mock("../editor-context", () => ({ useWorkflowEditor: () => ({ definition: { name: "Orders", version: 1 }, readOnly: false, isDirty: false, updateDefinition: () => {} }) }));
vi.mock("@elsa-workflows/react-studio-sdk/designer/index", () => ({ useDesignerState: () => undefined }));
vi.mock("@elsa-workflows/react-studio-sdk/navigation/link", () => ({ default: ({ children }: { children?: ReactNode }) => <a>{children}</a> }));
vi.mock("./issues-popover", () => ({ IssuesPopover: () => null }));
vi.mock("./shortcuts-dialog", () => ({ ShortcutsDialog: () => null }));
// Render the menus open and inline: only the items matter here.
vi.mock("@elsa-workflows/react-studio-ui/dropdown-menu", () => {
  const Part = ({ children }: { children?: ReactNode }) => <div>{children}</div>;
  const Item = ({ children, onClick }: { children?: ReactNode; onClick?: () => void }) => <button role="menuitem" onClick={onClick}>{children}</button>;
  return { DropdownMenu: Part, DropdownMenuCheckboxItem: Part, DropdownMenuContent: Part, DropdownMenuGroup: Part, DropdownMenuItem: Item, DropdownMenuLabel: Part, DropdownMenuSeparator: Part, DropdownMenuTrigger: Part };
});

Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
const container = document.body.appendChild(document.createElement("div"));
const root = createRoot(container);
afterEach(async () => { await act(() => root.render(null)); await studioI18n.changeLanguage("en"); });

const noop = () => {};
const props: EditorHeaderProps = {
  state: { view: "designer", showToolbox: true, showProperties: true, showMinimap: true, autoSave: false, showContext: false },
  saving: false, viewingOldVersion: false, canPublish: false, canRetract: false, canRunPublishedWorkflow: false,
  onChange: noop, onSave: noop, onPublish: noop, onUnpublish: noop, onRun: noop, onSaveAs: noop, onExport: noop, onImport: noop, onBackToLatest: noop,
};
const menuItem = (name: string) => [...container.querySelectorAll('[role="menuitem"]')].find((item) => item.textContent?.trim() === name);

it("offers saving a copy with a copy icon instead of an upload icon", async () => {
  const onSaveAs = vi.fn();
  await act(() => root.render(<EditorHeader {...props} onSaveAs={onSaveAs} />));

  const item = menuItem("Save a copy…");
  expect(item?.querySelector("svg.lucide-copy")).not.toBeNull();
  await act(() => (item as HTMLButtonElement).click());
  expect(onSaveAs).toHaveBeenCalledOnce();

  await act(async () => { await studioI18n.changeLanguage("nl"); });
  expect(menuItem("Kopie opslaan…")).toBeDefined();
});
