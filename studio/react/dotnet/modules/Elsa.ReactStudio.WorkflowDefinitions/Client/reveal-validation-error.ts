import { ApiError } from "@elsa-workflows/react-studio-api-client/http";
import { indexActivities, resolveContainer, revealActivity, type DesignerStore } from "@elsa-workflows/react-studio-sdk/designer/index";

/**
 * Selects the first step the server rejected and opens its properties. Diagnostics that name no step,
 * or one that is no longer on the canvas, are skipped. Returns whether a step was selected.
 */
export function revealValidationError(store: DesignerStore, error: unknown): boolean {
  if (!(error instanceof ApiError)) return false;
  const revealed = (error.problem.validationErrors ?? []).some((e) => {
    const stepId = e.activityId ? findVisibleStep(store, e.activityId) : undefined;
    return !!stepId && revealActivity(store, stepId);
  });
  if (revealed) store.getState().requestSettings();
  return revealed;
}

/**
 * A step held in another step's slot, such as the `then` of an If, is not on a canvas itself: returns the
 * step that holds it. Children of a state machine are kept, because `revealActivity` selects their state or transition.
 */
function findVisibleStep(store: DesignerStore, activityId: string): string | undefined {
  const { root } = store.getState();
  const activities = indexActivities(root);
  let id = activityId;
  for (let entry = activities.get(id); entry; entry = activities.get(id)) {
    if (!entry.owner || resolveContainer(root, entry.path)?.id === entry.owner.activityId) return id;
    id = entry.owner.activityId;
  }
  return undefined;
}
