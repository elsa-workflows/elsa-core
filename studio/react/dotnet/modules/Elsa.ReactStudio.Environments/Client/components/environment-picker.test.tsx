// @vitest-environment jsdom
import { act } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { ApiError } from "@elsa-workflows/react-studio-api-client/http";
import { EnvironmentPicker } from "./environment-picker";

const { client, servers } = vi.hoisted(() => ({
  client: { http: { get: vi.fn() }, descriptors: { installedFeatures: vi.fn() } },
  servers: [
    { name: "First", url: "https://first.example.invalid/elsa/api" },
    { name: "Second", url: "https://second.example.invalid/elsa/api" },
  ],
}));
vi.mock("@elsa-workflows/react-studio-api-client/react", () => ({ useElsaClient: () => client, useQueryScope: () => servers[0].url }));
vi.mock("@elsa-workflows/react-studio-auth", () => ({ useAuth: () => ({ status: "authenticated" }) }));
vi.mock("@elsa-workflows/react-studio-sdk/config-provider", () => ({ useStudioConfig: () => ({ servers }) }));

Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
const container = document.body.appendChild(document.createElement("div"));
let root: ReturnType<typeof createRoot>;
let queryClient: QueryClient;

beforeEach(() => {
  root = createRoot(container);
  queryClient = new QueryClient();
  client.http.get.mockResolvedValue({ environments: [{ name: "Advertised", serverUrl: "https://advertised.example.invalid/elsa/api" }] });
});

afterEach(async () => {
  await act(() => root.unmount());
  queryClient.clear();
  vi.resetAllMocks();
});

const installed = (namespace: string, name: string) =>
  client.descriptors.installedFeatures.mockResolvedValue({ items: [{ name, namespace, fullName: `${namespace}.${name}`, displayName: name }] });

async function openPicker() {
  await act(async () => root.render(<QueryClientProvider client={queryClient}><EnvironmentPicker /></QueryClientProvider>));
  await vi.waitFor(() => expect(queryClient.isFetching()).toBe(0));
  await act(async () => container.querySelector("button")!.click());
  return document.body.textContent;
}

it("does not request environments from a server without the environments feature", async () => {
  // The name under which a host reports this studio module itself.
  installed("Elsa.ReactStudio.Environments", "ReactStudio.Environments");

  const text = await openPicker();

  expect(text).toContain("Second");
  expect(client.http.get).not.toHaveBeenCalled();
  expect(client.descriptors.installedFeatures).toHaveBeenCalled();
});

it("lists the environments advertised by a server with the environments feature", async () => {
  installed("Elsa", "Environments");

  expect(await openPicker()).toContain("https://advertised.example.invalid/elsa/api");
});

it("lists the environments advertised by an older server without a feature catalog", async () => {
  client.descriptors.installedFeatures.mockRejectedValue(new ApiError({ status: 404, title: "Not Found" }));

  expect(await openPicker()).toContain("https://advertised.example.invalid/elsa/api");
});

it("keeps the configured servers when the feature catalog cannot be read", async () => {
  client.descriptors.installedFeatures.mockRejectedValue(new ApiError({ status: 500, title: "Server Error" }));

  expect(await openPicker()).toContain("Second");
  expect(client.http.get).not.toHaveBeenCalled();
});
