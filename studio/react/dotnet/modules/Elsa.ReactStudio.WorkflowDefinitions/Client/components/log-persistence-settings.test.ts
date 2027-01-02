import { expect, it } from "vitest";
import { defaultLogPersistenceRule, setDefaultLogPersistenceRule } from "./log-persistence-settings";

const strategy = (name: string) => `Elsa.Workflows.LogPersistence.Strategies.${name}, Elsa.Workflows.Core`;

it("reads the rule the runtime uses, falling back to the legacy default", () => {
  const rule = { evaluationMode: "Strategy" as const, strategyType: strategy("Exclude") };
  expect(defaultLogPersistenceRule({ logPersistenceConfig: { default: rule }, logPersistenceMode: { default: "Include" } })).toEqual(rule);
  expect(defaultLogPersistenceRule({ logPersistenceConfig: { default: null }, logPersistenceMode: { default: "Include" } })).toEqual({ evaluationMode: "Strategy", strategyType: strategy("Include") });
  expect(defaultLogPersistenceRule({ logPersistenceMode: { default: 2 } })?.strategyType).toBe(strategy("Exclude"));
  expect(defaultLogPersistenceRule({ logPersistenceConfig: {}, logPersistenceMode: {} })).toBeUndefined();
  expect(defaultLogPersistenceRule(undefined)).toBeUndefined();
});

it("changes only the default rule", () => {
  const before = {
    plugin: { keep: true },
    logPersistenceConfig: { internalState: { evaluationMode: "Strategy", strategyType: strategy("Exclude") }, inputs: { message: null }, future: 1 },
    logPersistenceMode: { default: "Include", outputs: { result: "Exclude" } },
  };
  const snapshot = structuredClone(before);
  const rule = { evaluationMode: "Expression" as const, expression: { type: "JavaScript", value: "'Include'" } };

  expect(setDefaultLogPersistenceRule(before, rule)).toEqual({ ...before, logPersistenceConfig: { ...before.logPersistenceConfig, default: rule } });
  expect(before).toEqual(snapshot);
});

it("clears the rule together with the legacy default the runtime would fall back to", () => {
  const cleared = setDefaultLogPersistenceRule({
    plugin: "keep",
    logPersistenceConfig: { default: { evaluationMode: "Strategy", strategyType: strategy("Exclude") }, inputs: { message: null } },
    logPersistenceMode: { default: "Include", outputs: { result: "Exclude" } },
  }, undefined);

  expect(cleared).toEqual({ plugin: "keep", logPersistenceConfig: { default: null, inputs: { message: null } }, logPersistenceMode: { outputs: { result: "Exclude" } } });
  expect(defaultLogPersistenceRule(cleared)).toBeUndefined();
});
