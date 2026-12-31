import { expect, test } from "@playwright/test";

test("HTTP status codes appear as ports and branches on the canvas and are saved", async ({ page }) => {
  const at = (x: number, y: number) => ({ designer: { position: { x, y } } });
  let definition = { id: "http-version", definitionId: "http", name: "HTTP", version: 1, isLatest: true, isPublished: false,
    createdAt: "2026-10-21T00:00:00Z", variables: [], inputs: [], outputs: [], outcomes: [], options: {}, customProperties: {},
    root: { id: "root", type: "Elsa.Flowchart", version: 1,
      activities: [
        { id: "flow", type: "Elsa.FlowSendHttpRequest", version: 1, metadata: at(0, 0),
          expectedStatusCodes: { typeName: "Int32[]", expression: { type: "Object", value: "[200,201]" } } },
        { id: "next", type: "Elsa.WriteLine", version: 1, metadata: at(420, 0) },
        { id: "send", type: "Elsa.SendHttpRequest", version: 1, metadata: at(0, 260), expectedStatusCodes: [{ statusCode: 200, future: "keep" }, { statusCode: 404 }] },
      ],
      connections: [{ source: { activity: "flow", port: "201" }, target: { activity: "next", port: "In" } }] } };
  const originalConnections = definition.root.connections;
  const saves: { root: typeof definition.root }[] = [];
  const descriptor = (name: string, displayName: string, rest: object = {}) =>
    ({ typeName: `Elsa.${name}`, name, displayName, version: 1, kind: "Action", category: "Tests", ports: [], inputs: [], outputs: [], ...rest });
  await page.route("**/elsa/api/**", async route => {
    const path = new URL(route.request().url()).pathname;
    let json: unknown = { items: [], totalCount: 0 };
    if (path.endsWith("workflow-definitions/by-definition-id/http")) json = definition;
    else if (path.endsWith("descriptors/activities")) json = { items: [
      descriptor("WriteLine", "Write line"),
      descriptor("FlowSendHttpRequest", "HTTP request (flow)", { ports: [{ name: "Done", type: "Flow" }] }),
      descriptor("SendHttpRequest", "HTTP request", { ports: [{ name: "Timeout", displayName: "Timeout", type: "Embedded" }] }),
    ] };
    else if (path.endsWith("workflow-definitions") && route.request().method() === "POST") {
      const model = route.request().postDataJSON().model;
      saves.push(model);
      definition = { ...definition, ...model };
      json = { workflowDefinition: definition };
    }
    await route.fulfill({ json });
  });
  await page.goto("/studio-preview/workflows/definitions/http/edit");

  const flow = page.locator('.react-flow__node[data-id="flow"]');
  for (const port of ["200", "201", "Unmatched status code", "Failed to connect", "Timeout", "Done"]) await expect(flow.getByText(port, { exact: true })).toBeVisible();
  await expect(page.locator(".react-flow__edge")).toHaveCount(1);

  const send = page.locator('.react-flow__node[data-id="send"]');
  await send.getByRole("button", { name: /^404/ }).click();
  const picker = page.getByRole("dialog");
  await picker.getByRole("button", { name: "A single activity instead…" }).click();
  await picker.getByText("Write line", { exact: true }).click();
  await expect(send.getByRole("button", { name: /^404/ })).toContainText("Elsa.WriteLine");

  await expect.poll(() => saves.length).toBeGreaterThan(0);
  const root = saves.at(-1)!.root;
  expect(root.activities.find(activity => activity.id === "send")?.expectedStatusCodes).toEqual([
    { statusCode: 200, future: "keep" },
    { statusCode: 404, activity: expect.objectContaining({ type: "Elsa.WriteLine" }) },
  ]);
  expect(root.connections).toEqual(originalConnections);
});
