import { expect, it } from "vitest";
import { ApiError } from "@elsa-workflows/react-studio-api-client/http";
import { describeError } from "./error-alert.js";

function problem(errors?: Record<string, string[]>) {
  return new ApiError({ status: 400, title: "One or more errors occurred!", errors });
}

it("shows messages that belong to no field without the server's grouping key", () => {
  expect(describeError(problem({ generalErrors: ["Trigger should have a payload"] }))).toBe("Trigger should have a payload");
  expect(describeError(problem({ generalErrors: ["Cron expression is required", "Names must be unique"] }))).toBe("Cron expression is required; Names must be unique");
});

it("keeps the names of fields the server reports", () => {
  expect(describeError(problem({ name: ["Required", "Too short"], generalErrors: ["Not saved"] }))).toBe("name: Required, Too short; Not saved");
});

it("falls back to the error's own message", () => {
  expect(describeError(problem())).toContain("One or more errors occurred!");
  expect(describeError(new Error("Offline"))).toBe("Offline");
  expect(describeError("Offline")).toBe("Offline");
});
