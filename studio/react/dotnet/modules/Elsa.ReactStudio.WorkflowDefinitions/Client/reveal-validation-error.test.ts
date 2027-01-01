import { expect, it } from "vitest";
import { ApiError } from "@elsa-workflows/react-studio-api-client/http";
import type { Flowchart } from "@elsa-workflows/react-studio-api-client/types/activities";
import { createDesignerStore } from "@elsa-workflows/react-studio-sdk/designer/index";
import { revealValidationError } from "./reveal-validation-error";

function createStore() {
  const root: Flowchart = { id: "root", nodeId: "root", type: "Elsa.Flowchart", version: 1, activities: [
    { id: "timer", nodeId: "root:timer", type: "Elsa.Timer", version: 1 },
    { id: "sequence", nodeId: "root:sequence", type: "Elsa.Sequence", version: 1, activities: [
      { id: "inner", nodeId: "root:sequence:inner", type: "Elsa.WriteLine", version: 1 },
    ] },
  ], connections: [] };
  return createDesignerStore(root);
}

function rejected(...activityIds: (string | null)[]) {
  return new ApiError({ status: 400, title: "One or more errors occurred!",
    validationErrors: activityIds.map((activityId) => ({ message: "Invalid", activityId, code: null })) });
}

it("selects the rejected step and asks for its properties", () => {
  const store = createStore();
  const before = store.getState().settingsRequest;
  expect(revealValidationError(store, rejected("timer"))).toBe(true);
  expect(store.getState().selectedIds).toEqual(["timer"]);
  expect(store.getState().settingsRequest).not.toBe(before);
});

it("opens the container of a nested step", () => {
  const store = createStore();
  expect(revealValidationError(store, rejected("inner"))).toBe(true);
  expect(store.getState().selectedIds).toEqual(["inner"]);
  expect(store.getState().path).not.toEqual([]);
});

it("skips diagnostics without a step on the canvas", () => {
  const store = createStore();
  expect(revealValidationError(store, rejected(null, "removed", "timer", "sequence"))).toBe(true);
  expect(store.getState().selectedIds).toEqual(["timer"]);
});

it("leaves the selection alone when no step can be shown", () => {
  const store = createStore();
  store.getState().select(["sequence"]);
  const before = store.getState().settingsRequest;
  for (const error of [rejected(null, "removed"), new ApiError({ status: 500, title: "Failed" }), new Error("Offline")]) {
    expect(revealValidationError(store, error)).toBe(false);
  }
  expect(store.getState().selectedIds).toEqual(["sequence"]);
  expect(store.getState().settingsRequest).toBe(before);
});
