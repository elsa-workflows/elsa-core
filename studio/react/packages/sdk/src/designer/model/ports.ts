import type { Activity, ActivityInput } from "@elsa-workflows/react-studio-api-client/types/activities";
import { DEFAULT_DONE_PORT, DEFAULT_IN_PORT } from "@elsa-workflows/react-studio-api-client/types/activities";
import type { ActivityDescriptor } from "@elsa-workflows/react-studio-api-client/types/descriptors";

export interface OutPort {
  name: string;
  displayName: string;
}

export interface EmbeddedPort {
  name: string;
  displayName: string;
}

export interface ActivityPorts {
  /** `undefined` for start activities, which cannot be targeted. */
  inPort?: string;
  outPorts: OutPort[];
  embeddedPorts: EmbeddedPort[];
}

function literalValue(input: unknown): unknown {
  const wrapped = input as ActivityInput | undefined;
  if (wrapped && typeof wrapped === "object" && "expression" in wrapped) return wrapped.expression?.value;
  return input;
}

function literalList(input: unknown): unknown[] {
  const value = literalValue(input);
  if (Array.isArray(value)) return value;
  if (typeof value !== "string") return [];
  try { const parsed: unknown = JSON.parse(value); return Array.isArray(parsed) ? parsed : []; }
  catch { return []; }
}

const HTTP_FLOW_TYPES = ["Elsa.FlowSendHttpRequest", "Elsa.DownloadHttpFile"];
const HTTP_FLOW_OUTCOMES = ["Unmatched status code", "Failed to connect", "Timeout", DEFAULT_DONE_PORT];

/** Subclasses have their own type name but inherit the wrapped input. `Elsa.SendHttpRequest` doesn't wrap it: its status codes are embedded branches. */
function isHttpFlowActivity(activity: Activity, descriptor: ActivityDescriptor | undefined) {
  return HTTP_FLOW_TYPES.includes(activity.type) || !!descriptor?.inputs?.some((i) => i.name === "ExpectedStatusCodes" && i.isWrapped === true);
}

function httpFlowOutcomes(activity: Activity): string[] {
  // The server defaults an input that was never set to 200; an emptied list stays empty.
  const codes = activity.expectedStatusCodes == null ? [200] : literalList(activity.expectedStatusCodes);
  // Like the server, accept 32-bit integers and decimal text such as "200", but not "0x1F4" or "2e2".
  const numbers = codes.filter((c) => typeof c === "number" || (typeof c === "string" && /^\s*[+-]?\d+\s*$/.test(c))).map(Number);
  return [...numbers.filter((n) => (n | 0) === n).map(String), ...HTTP_FLOW_OUTCOMES];
}

/**
 * Mirrors the studio's activity port providers:
 *  - every `Flow` port of the descriptor is an outgoing handle;
 *  - `Elsa.FlowSwitch` adds one handle per case label;
 *  - HTTP flow activities add one handle per expected status code, then their fixed outcomes;
 *  - any input with the `dynamic-outcomes` UI hint adds a handle per listed outcome;
 *  - with no flow ports the activity exposes a single `Done` handle unless it is terminal;
 *  - `Embedded` ports are nested slots rather than handles.
 */
export function computePorts(activity: Activity, descriptor: ActivityDescriptor | undefined): ActivityPorts {
  const embeddedPorts: EmbeddedPort[] = [];
  const outPorts: OutPort[] = [];

  for (const port of descriptor?.ports ?? []) {
    if (port.type === "Embedded") embeddedPorts.push({ name: port.name, displayName: port.displayName ?? port.name });
    else outPorts.push({ name: port.name, displayName: port.displayName ?? port.name });
  }

  if (activity.type === "Elsa.FlowSwitch") {
    const cases = (literalValue(activity.cases) as { label?: string }[] | undefined) ?? [];
    const names = cases.map((c) => c.label).filter((l): l is string => !!l);
    outPorts.unshift(...names.map((n) => ({ name: n, displayName: n })));
  }

  if (isHttpFlowActivity(activity, descriptor)) outPorts.unshift(...httpFlowOutcomes(activity).map((name) => ({ name, displayName: name })));

  for (const input of descriptor?.inputs ?? []) {
    if (input.uiHint !== "dynamic-outcomes") continue;
    const outcomes = literalList(activity[portPropertyNameOf(input.name)]);
    const options = input.uiSpecifications?.DynamicOutcomesOptions as { fixedOutcomes?: unknown; FixedOutcomes?: unknown } | undefined;
    const fixed = options?.fixedOutcomes ?? options?.FixedOutcomes;
    const names = [...outcomes, ...(Array.isArray(fixed) ? fixed : [])].filter((name): name is string => typeof name === "string" && !!name);
    outPorts.push(...names.map(name => ({ name, displayName: name })));
  }

  if (outPorts.length === 0 && !descriptor?.isTerminal) outPorts.push({ name: DEFAULT_DONE_PORT, displayName: "Done" });

  const unique = outPorts.filter((p, i, arr) => arr.findIndex((x) => x.name === p.name) === i);
  return { inPort: descriptor?.isStart ? undefined : DEFAULT_IN_PORT, outPorts: unique, embeddedPorts };
}

function portPropertyNameOf(inputName: string) {
  return inputName.charAt(0).toLowerCase() + inputName.slice(1);
}
