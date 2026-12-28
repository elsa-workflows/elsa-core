import { expect, it } from "vitest";
import { formatShortcut } from "./shortcut";

it.each([
  ["Undo (⌘Z)", "Undo (Ctrl+Z)"],
  ["⌘ Z / ⇧ ⌘ Z", "Ctrl+Z / Ctrl+Shift+Z"],
  ["Redo (⇧⌘Z)", "Redo (Ctrl+Shift+Z)"],
  ["⇧ + drag", "Shift + drag"],
  ["Delete (⌫)", "Delete (Del)"],
  ["F2", "F2"],
])("spells out %s for other platforms", (label, expected) => {
  expect(formatShortcut(label, false)).toBe(expected);
  expect(formatShortcut(label, true)).toBe(label);
});
