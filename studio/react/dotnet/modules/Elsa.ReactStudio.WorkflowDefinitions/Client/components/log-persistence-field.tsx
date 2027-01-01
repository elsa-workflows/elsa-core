"use client";
import { useTranslation } from "@elsa-workflows/react-studio-sdk/localization";
import { useMemo } from "react";
import type { Expression } from "@elsa-workflows/react-studio-api-client/types/activities";
import type { InputDescriptor } from "@elsa-workflows/react-studio-api-client/types/descriptors";
import { useExpressionDescriptors, useLogPersistenceStrategies } from "@elsa-workflows/react-studio-api-client/hooks/descriptors";
import type { UiHintContext } from "@elsa-workflows/react-studio-sdk";
import { selectableSyntaxes } from "@elsa-workflows/react-studio-sdk/activity-expressions";
import { ExpressionEditor } from "@elsa-workflows/react-studio-sdk/components";
import { Field } from "@elsa-workflows/react-studio-ui/common/field";
import { SimpleSelect } from "@elsa-workflows/react-studio-ui/common/simple-select";
import { useWorkflowEditor } from "../editor-context";
import { defaultLogPersistenceRule, isExpressionRule, setDefaultLogPersistenceRule, type LogPersistenceRule } from "./log-persistence-settings";

/** Select entry for expression mode; strategies are identified by type name, so it cannot clash with one. */
const EXPRESSION = "__expression__";
const DESCRIPTOR: InputDescriptor = { name: "Persist", typeName: "LogPersistenceMode", defaultSyntax: "Literal" };
const INHERIT: Expression = { type: "Literal", value: "Inherit" };

/** Edits the workflow's default log persistence rule: a strategy, or an expression returning a `LogPersistenceMode`. */
export function LogPersistenceField({ id }: { id: string }) {
  const _t = useTranslation();
  const { definition, updateDefinition, readOnly } = useWorkflowEditor();
  const strategies = useLogPersistenceStrategies();
  const { items: expressionDescriptors } = useExpressionDescriptors();
  const syntaxes = useMemo(() => selectableSyntaxes(expressionDescriptors), [expressionDescriptors]);
  // The rule belongs to the workflow, so there is no activity: only the workflow's own members can be bound or completed.
  const context = useMemo<UiHintContext>(() => ({
    workflowDefinitionId: definition.definitionId,
    activityType: "",
    activityVersion: 0,
    activity: {},
    variables: (definition.variables ?? []).map((v) => ({ id: v.id, name: v.name, typeName: v.typeName })),
    outputs: [],
    inputs: definition.inputs ?? [],
  }), [definition.definitionId, definition.variables, definition.inputs]);

  const rule = defaultLogPersistenceRule(definition.customProperties);
  const usesExpression = isExpressionRule(rule);
  const strategyType = rule?.strategyType ?? undefined;
  const options = strategies.items.map((s) => ({ value: s.typeName, label: s.displayName }));
  // Keep showing a saved strategy that the server does not (or cannot currently) list.
  if (strategyType && !usesExpression && !options.some((o) => o.value === strategyType)) options.unshift({ value: strategyType, label: _t("{{value0}} (current)", { value0: strategyType }) });

  const change = (next: LogPersistenceRule | undefined) => updateDefinition((d) => ({ customProperties: setDefaultLogPersistenceRule(d.customProperties, next) }));
  const select = (value: string | undefined) => {
    if (!value) change(undefined);
    else if (value === EXPRESSION) change({ ...rule, evaluationMode: "Expression", expression: rule?.expression ?? INHERIT });
    else change({ ...rule, evaluationMode: "Strategy", strategyType: value });
  };

  return (
    <Field htmlFor={id} label={_t("Log persistence strategy")}>
      <SimpleSelect
        id={id}
        value={usesExpression ? EXPRESSION : strategyType}
        allowEmpty
        disabled={readOnly}
        options={[...options, { value: EXPRESSION, label: _t("Expression") }]}
        onChange={select}
      />
      {rule && usesExpression && (
        <ExpressionEditor
          descriptor={DESCRIPTOR}
          value={{ typeName: DESCRIPTOR.typeName, expression: rule.expression ?? INHERIT }}
          syntaxes={syntaxes}
          context={context}
          readOnly={readOnly}
          onChange={(next) => change({ ...rule, expression: next?.expression ?? INHERIT })}
        >
          {(literal) => (
            <SimpleSelect
              aria-label={_t("{{value0}} expression value", { value0: _t("Default log persistence") })}
              value={typeof literal.value === "number" ? ["Inherit", "Include", "Exclude"][literal.value] : String(literal.value ?? "Inherit")}
              disabled={readOnly}
              options={[
                { value: "Inherit", label: _t("Inherit") },
                { value: "Include", label: _t("Include") },
                { value: "Exclude", label: _t("Exclude") },
              ]}
              onChange={literal.onChange}
            />
          )}
        </ExpressionEditor>
      )}
    </Field>
  );
}
