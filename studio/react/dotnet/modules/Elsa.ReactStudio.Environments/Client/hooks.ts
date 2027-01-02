"use client";

import { useQuery } from "@tanstack/react-query";
import { useMemo } from "react";
import { ApiError } from "@elsa-workflows/react-studio-api-client/http";
import { useElsaClient, useQueryScope } from "@elsa-workflows/react-studio-api-client/react";
import { useRemoteFeatures } from "@elsa-workflows/react-studio-ui/runtime/remote-features";
import { environmentsApi, type EnvironmentsResponse } from "./api";

export const environmentKeys = {
  list: (scope: string) => [scope, "environments"] as const,
};

export function useEnvironmentsApi() {
  const client = useElsaClient();
  return useMemo(() => environmentsApi(client.http), [client]);
}

const EMPTY: EnvironmentsResponse = { environments: [], defaultEnvironmentName: null };

/**
 * Environments the active server advertises. Only servers with the `Elsa.Environments` feature have
 * the endpoint, so others are not asked. Older servers without a feature catalog are still asked; a
 * 404 from them resolves to an empty list so the picker degrades to the configured servers alone.
 */
export function useServerEnvironments() {
  const api = useEnvironmentsApi();
  const scope = useQueryScope();
  const { catalog, legacyWithoutCatalog } = useRemoteFeatures();
  return useQuery({
    queryKey: environmentKeys.list(scope),
    queryFn: async ({ signal }) => {
      try {
        return await api.list(signal);
      } catch (err) {
        if (err instanceof ApiError && err.status === 404) return EMPTY;
        throw err;
      }
    },
    enabled: legacyWithoutCatalog || catalog.has("Elsa.Environments"),
    retry: false,
    staleTime: 5 * 60_000,
  });
}
