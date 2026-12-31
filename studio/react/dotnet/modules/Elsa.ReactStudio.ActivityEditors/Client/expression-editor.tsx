"use client";
import { message, useTranslation } from "@elsa-workflows/react-studio-sdk/localization";


import { ChevronDown } from "lucide-react";
import type { ReactNode } from "react";
import { ExpressionCodeEditor } from "./expression-code-editor";
import { Button } from "@elsa-workflows/react-studio-ui/button";
import { DropdownMenu, DropdownMenuContent, DropdownMenuRadioGroup, DropdownMenuRadioItem, DropdownMenuTrigger } from "@elsa-workflows/react-studio-ui/dropdown-menu";
import { Tooltip, TooltipContent, TooltipTrigger } from "@elsa-workflows/react-studio-ui/tooltip";
import type { ActivityInput } from "@elsa-workflows/react-studio-api-client/types/activities";
import type { InputDescriptor } from "@elsa-workflows/react-studio-api-client/types/descriptors";
import { expressionText, isBindingSyntax, languageForSyntax, LITERAL, makeInput, OBJECT, syntaxOf } from "@elsa-workflows/react-studio-sdk/activity-expressions";
import { BindingPicker } from "./editors/binding-picker";
import type { UiHintContext } from "./types";

const SYNTAX_LABELS: Record<string, string> = { Literal: message("Literal"), JavaScript: "JavaScript", CSharp: "C#", Python: "Python", Liquid: "Liquid", Object: "JSON", Variable: message("Variable"), Input: message("Workflow input") };

/**
 * Wraps a literal control with a syntax switcher. In `Literal` mode the child control edits the raw
 * value; in any other mode a code editor edits the expression text. This is the single place that
 * knows how wrapped inputs are encoded, so individual UI-hint editors only deal with literal values.
 */
export function ExpressionEditor({
  descriptor,
  value,
  onChange,
  syntaxes,
  readOnly,
  children,
  /** Syntaxes allowed for this control (e.g. a JSON editor offers Object as its literal). */
  literalSyntax = LITERAL,
  context,
}: {
  descriptor: InputDescriptor;
  value: ActivityInput | undefined;
  onChange: (value: ActivityInput | undefined) => void;
  syntaxes: string[];
  readOnly?: boolean;
  children: (literal: { value: unknown; onChange: (v: unknown) => void }) => ReactNode;
  literalSyntax?: typeof LITERAL | typeof OBJECT;
  context?: UiHintContext;
}) {
  const _t = useTranslation();
  const current = syntaxOf(value, descriptor);
  const language = languageForSyntax(current);
  const isLiteral = current === LITERAL || current === OBJECT || current === "Json";
  // Matches the item checked in the menu.
  const selectedSyntax = isLiteral ? literalSyntax : current;
  const syntaxLabel = _t(SYNTAX_LABELS[selectedSyntax] ?? selectedSyntax);
  // Variable / Input bind to a workflow member and are edited with a picker, never as text.
  const isBinding = isBindingSyntax(current);
  const options = syntaxes.includes(literalSyntax) ? syntaxes : [literalSyntax, ...syntaxes.filter((s) => s !== LITERAL)];

  const setSyntax = (syntax: string) => {
    if (syntax === current) return;
    // A binding holds an object, so its text form is meaningless to carry into a code editor.
    const text = isBinding ? "" : expressionText(value?.expression);
    if (isBindingSyntax(syntax)) onChange(makeInput(descriptor, { type: syntax, value: undefined }));
    else if (syntax === LITERAL || syntax === OBJECT) onChange(makeInput(descriptor, { type: syntax, value: syntax === OBJECT ? tryParse(text) : isBinding ? undefined : value?.expression?.value }));
    else onChange(makeInput(descriptor, { type: syntax, value: isLiteral || isBinding ? "" : text }));
  };

  return (
    <div className="flex gap-1.5">
      <div className="min-w-0 flex-1">
        {isBinding ? (
          <BindingPicker syntax={current} descriptor={descriptor} value={value} onChange={onChange} context={context} readOnly={readOnly} />
        ) : isLiteral ? (
          children({
            value: value?.expression?.value,
            onChange: (v) => onChange(makeInput(descriptor, { type: literalSyntax === OBJECT ? OBJECT : current === "Json" ? OBJECT : current, value: v })),
          })
        ) : (
          <ExpressionCodeEditor
            value={expressionText(value?.expression)}
            onChange={(text) => onChange(makeInput(descriptor, { type: current, value: text }))}
            language={language}
            height="auto"
            minimal
            readOnly={readOnly}
            context={context}
            propertyName={descriptor.name}
            placeholder={_t("{{value0}} expression", { value0: syntaxLabel })}
          />
        )}
      </div>
      {options.length > 1 && (
        <DropdownMenu>
          <Tooltip>
            <TooltipTrigger render={<DropdownMenuTrigger render={<Button variant="outline" size="sm" className="max-w-28 shrink-0 gap-0.5 px-1.5 text-xs font-normal text-muted-foreground" disabled={readOnly} aria-label={`${_t("Syntax:")} ${syntaxLabel}`} />} />}>
              <span className="truncate">{syntaxLabel}</span>
              <ChevronDown className="size-3" />
            </TooltipTrigger>
            <TooltipContent>{_t("Syntax:")}{" "}{syntaxLabel}</TooltipContent>
          </Tooltip>
          <DropdownMenuContent align="end">
            <DropdownMenuRadioGroup value={selectedSyntax} onValueChange={(v) => setSyntax(String(v))}>
              {options.map((s) => (
                <DropdownMenuRadioItem key={s} value={s}>
                  {_t(SYNTAX_LABELS[s] ?? s)}
                </DropdownMenuRadioItem>
              ))}
            </DropdownMenuRadioGroup>
          </DropdownMenuContent>
        </DropdownMenu>
      )}
    </div>
  );
}

function tryParse(text: string): unknown {
  try {
    return text ? JSON.parse(text) : undefined;
  } catch {
    return text;
  }
}
