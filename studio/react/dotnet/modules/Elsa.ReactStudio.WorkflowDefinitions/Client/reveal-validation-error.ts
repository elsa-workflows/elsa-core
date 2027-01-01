import { ApiError } from "@elsa-workflows/react-studio-api-client/http";
import { revealActivity, type DesignerStore } from "@elsa-workflows/react-studio-sdk/designer/index";

/**
 * Selects the first step the server rejected and opens its properties. Diagnostics that name no step,
 * or one that is no longer on the canvas, are skipped. Returns whether a step was selected.
 */
export function revealValidationError(store: DesignerStore, error: unknown): boolean {
  if (!(error instanceof ApiError)) return false;
  const revealed = (error.problem.validationErrors ?? []).some((e) => !!e.activityId && revealActivity(store, e.activityId));
  if (revealed) store.getState().requestSettings();
  return revealed;
}
