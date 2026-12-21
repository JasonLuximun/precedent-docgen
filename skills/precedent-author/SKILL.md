---
name: precedent-author
description: Convert a law firm's Word precedent into a Precedent DocGen template (merge fields, conditional clauses, repeating rows), then verify it with the precedent-docgen MCP tools. Use when someone asks to automate, templatise or "make fillable" a legal precedent or letter.
---

# Precedent author

You turn an existing precedent (a .docx a lawyer already uses) into a template the Precedent DocGen engine can fill.
The lawyer stays the author of the legal text. You only mark where the variables, options and lists are.

## Template syntax (exactly what the engine supports)

| Need | Write | Notes |
|---|---|---|
| A value | `{{Client.Name}}` | Dotted path into the matter JSON. Case-insensitive. |
| Formatting | `{{Costs.Total \| currency}}` | Filters: `currency` ($1,234.50), `date` (16 November 2026), `date:"dd/MM/yyyy"`, `abn` (51 824 753 556), `upper`, `lower`, `default:"None."` |
| Optional clause | `{{#if Path}}` ... `{{else}}` ... `{{/if}}` | Each marker must be **alone in its own paragraph**. Works in the body and inside table cells. |
| Negative clause | `{{#unless Path}}` ... `{{/unless}}` | |
| Conditions | `Path`, `!Path`, `Path == "Full"`, `Path > 3000`, joined by `&&` / `\|\|` | Quote text. A missing path is false. |
| Repeating table row | first cell starts `{{#each Costs.Stages}}`, last cell ends `{{/each}}` | Inside the row use `{{item.Name}}` and `{{@index}}` (1-based). |

Not supported: inline conditions inside a sentence, nested loops, images. Say so rather than inventing syntax.

## Steps

1. Read the precedent. List every blank, square-bracket placeholder, "[delete if not applicable]" note and
   schedule table. Ask the lawyer about anything whose meaning is unclear; do not guess legal intent.
2. Propose a matter JSON shape (group by party, matter, costs). Reuse names from existing templates
   (`describe_template`) so data entry is shared across precedents.
3. Mark the template. Optional clauses become `{{#if}}` blocks with the marker in its own paragraph.
4. If the precedent depends on a rule (thresholds, jurisdiction), use a rule that exists (`check_costs_disclosure`,
   ABN checks) or flag that a new enricher is needed. Never encode legal thresholds only in template text.
5. Verify with the MCP server:
   - `describe_template` shows the fields you expect, no stray tokens.
   - `validate_matter` with a realistic sample returns no missing fields and no rule errors.
   - `generate_document` for each branch (e.g. under and over $3,000) and read the output back.
6. Hand back: the template, the sample matter JSON, and a short list of assumptions for the lawyer to confirm.

Generated documents are drafts for a lawyer to review. Keep the precedent's licence attribution (for example
CC BY 4.0 footers) intact.
