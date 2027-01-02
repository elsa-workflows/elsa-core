import type { Expression } from "@elsa-workflows/react-studio-api-client/types/activities";

/** The workflow's default log rule, as the runtime reads it from `customProperties.logPersistenceConfig.default`. */
export interface LogPersistenceRule {
  evaluationMode: "Strategy" | "Expression" | 0 | 1;
  strategyType?: string | null;
  expression?: Expression | null;
  [key: string]: unknown;
}

type CustomProperties = Record<string, unknown> | undefined;

const MODES = ["Inherit", "Include", "Exclude"];

/** Reads the rule the runtime would use, including the older `logPersistenceMode`, without changing the definition. */
export function defaultLogPersistenceRule(customProperties: CustomProperties): LogPersistenceRule | undefined {
  const current = asRecord(customProperties?.logPersistenceConfig)?.default as LogPersistenceRule | null | undefined;
  if (current != null) return current;
  const legacy = asRecord(customProperties?.logPersistenceMode)?.default;
  if (typeof legacy !== "string" && typeof legacy !== "number") return undefined;
  const mode = typeof legacy === "number" ? MODES[legacy] : legacy;
  return { evaluationMode: "Strategy", strategyType: mode && MODES.includes(mode) ? `Elsa.Workflows.LogPersistence.Strategies.${mode}, Elsa.Workflows.Core` : String(legacy) };
}

/** Replaces only the default rule; other log rules and custom properties are kept. */
export function setDefaultLogPersistenceRule(customProperties: CustomProperties, rule: LogPersistenceRule | undefined): Record<string, unknown> {
  const next: Record<string, unknown> = {
    ...customProperties,
    logPersistenceConfig: { ...asRecord(customProperties?.logPersistenceConfig), default: rule ?? null },
  };
  const legacy = asRecord(customProperties?.logPersistenceMode);
  // The runtime falls back from null to the legacy default, so clearing has to remove that one too.
  if (!rule && legacy && "default" in legacy) {
    const rest = { ...legacy };
    delete rest.default;
    next.logPersistenceMode = rest;
  }
  return next;
}

export function isExpressionRule(rule: LogPersistenceRule | undefined): boolean {
  return rule?.evaluationMode === "Expression" || rule?.evaluationMode === 1;
}

function asRecord(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
}
