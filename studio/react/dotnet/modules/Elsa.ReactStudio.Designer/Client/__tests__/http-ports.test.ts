import { describe, expect, it } from "vitest";
import type { Activity } from "@elsa-workflows/react-studio-api-client/types/activities";
import type { ActivityDescriptor } from "@elsa-workflows/react-studio-api-client/types/descriptors";
import { cloneActivity, emptyFlowchart, indexActivities } from "@elsa-workflows/react-studio-sdk/designer/model/flowchart-ops";
import { childActivities, findSlotOf, getSlot, listSlots, setSlot } from "@elsa-workflows/react-studio-sdk/designer/model/containers";
import { computePorts } from "@elsa-workflows/react-studio-sdk/designer/model/ports";

const fixedOutcomes = ["Unmatched status code", "Failed to connect", "Timeout", "Done"];

describe("HTTP flow ports", () => {
  const outcomes = (expectedStatusCodes: unknown, type = "Elsa.FlowSendHttpRequest", descriptor?: Partial<ActivityDescriptor>) =>
    computePorts({ id: "http", type, version: 1, expectedStatusCodes } as Activity, { ports: [{ name: "Done", type: "Flow" }], inputs: [], ...descriptor } as unknown as ActivityDescriptor)
      .outPorts.map((port) => port.name);
  const objectInput = (value: unknown) => ({ typeName: "Int32[]", expression: { type: "Object", value } });

  it.each(["Elsa.FlowSendHttpRequest", "Elsa.DownloadHttpFile"])("lists the status codes of %s before its fixed outcomes", (type) => {
    expect(outcomes(objectInput("[200,201]"), type)).toEqual(["200", "201", ...fixedOutcomes]);
  });

  it.each([
    ["an array", [200, 404], ["200", "404"]],
    ["numbers stored as text", '["200","404"]', ["200", "404"]],
    ["an emptied list", "[]", []],
    ["an expression that isn't a list", "getStatusCodes()", []],
    ["invalid items", '[200,null,"","abc",200.5,"0x1F4","2e2"]', ["200"]],
    ["numbers outside the server's integer range", `[200,2147483648,"2147483648","${"9".repeat(309)}"]`, ["200"]],
  ])("reads %s", (_, value, codes) => {
    expect(outcomes(objectInput(value))).toEqual([...codes, ...fixedOutcomes]);
  });

  it("uses the server's default when the input was never set", () => {
    expect(outcomes(undefined)).toEqual(["200", ...fixedOutcomes]);
  });

  it("supports derived activities and keeps their own outcomes", () => {
    const descriptor = {
      inputs: [{ name: "ExpectedStatusCodes", isWrapped: true }],
      ports: [{ name: "Escalated", type: "Flow" }, { name: "Done", type: "Flow" }],
    } as unknown as Partial<ActivityDescriptor>;
    expect(outcomes(objectInput("[200]"), "Example.CallApi", descriptor)).toEqual(["200", ...fixedOutcomes, "Escalated"]);
  });
});

describe("SendHttpRequest branches", () => {
  const descriptor = {
    typeName: "Elsa.SendHttpRequest",
    inputs: [{ name: "ExpectedStatusCodes", isWrapped: false }],
    ports: ["UnmatchedStatusCode", "FailedToConnect", "Timeout"].map((name) => ({ name, type: "Embedded" })),
  } as unknown as ActivityDescriptor;
  const child = (id: string): Activity => ({ id, type: "Elsa.WriteLine", version: 1 });
  const request = (cases: unknown, rest: object = {}): Activity => ({ id: "http", type: "Elsa.SendHttpRequest", version: 1, expectedStatusCodes: cases, ...rest }) as Activity;

  it("lists one slot per status code before the fallbacks and keeps a single Done port", () => {
    const activity = request([{ statusCode: 200, activity: child("ok") }, { statusCode: 404 }]);
    expect(listSlots(activity, descriptor).map(({ slot, label, child: occupant }) => [slot, label, occupant?.id])).toEqual([
      ["expectedStatusCodes.0.activity", "200", "ok"],
      ["expectedStatusCodes.1.activity", "404", undefined],
      ["unmatchedStatusCode", "UnmatchedStatusCode", undefined],
      ["failedToConnect", "FailedToConnect", undefined],
      ["timeout", "Timeout", undefined],
    ]);
    expect(computePorts(activity, descriptor).outPorts.map((port) => port.name)).toEqual(["Done"]);
  });

  it("adds no slots for an empty or missing list", () => {
    for (const cases of [[], undefined]) expect(listSlots(request(cases), descriptor)).toHaveLength(3);
  });

  it("assigns and clears a branch without losing the other fields of the case", () => {
    const empty = request([{ statusCode: 200, future: "keep" }]);
    const assigned = setSlot(empty, "expectedStatusCodes.0.activity", child("ok"));
    expect(assigned.expectedStatusCodes).toEqual([{ statusCode: 200, future: "keep", activity: child("ok") }]);
    expect(setSlot(assigned, "expectedStatusCodes.0.activity", undefined)).toEqual(empty);
  });

  it("finds branch activities with and without a descriptor", () => {
    const activity = request([{ statusCode: 200, activity: child("ok") }], { timeout: child("late") });
    for (const known of [descriptor, undefined]) {
      expect(childActivities(activity, known).map((c) => c.id)).toEqual(["ok", "late"]);
      expect(findSlotOf(activity, "ok", known)).toBe("expectedStatusCodes.0.activity");
      expect(findSlotOf(activity, "late", known)).toBe("timeout");
    }
    expect(indexActivities({ ...emptyFlowchart("root"), activities: [activity] }).get("ok")?.owner).toEqual({ activityId: "http", slot: "expectedStatusCodes.0.activity" });
  });

  it("gives copied branch activities new IDs", () => {
    const original = request([{ statusCode: 200, future: "keep", activity: child("ok") }]);
    const copy = cloneActivity(original, "root", { ...emptyFlowchart("root"), activities: [original] });
    const copiedChild = getSlot(copy, "expectedStatusCodes.0.activity");
    expect(copiedChild?.type).toBe("Elsa.WriteLine");
    expect(copiedChild?.id).not.toBe("ok");
    expect(copy.expectedStatusCodes).toEqual([{ statusCode: 200, future: "keep", activity: copiedChild }]);
  });
});
