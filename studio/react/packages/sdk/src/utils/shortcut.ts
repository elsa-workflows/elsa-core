const isApple = () => typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform);

/** Shortcut labels are written with Apple key symbols; elsewhere this spells out the matching keys. */
export function formatShortcut(label: string, apple = isApple()): string {
  if (apple) return label;
  return label
    .replace(/⇧\s?⌘\s?/g, "Ctrl+Shift+")
    .replace(/⌘\s?/g, "Ctrl+")
    .replace(/⇧/g, "Shift")
    .replace(/⌫/g, "Del");
}
