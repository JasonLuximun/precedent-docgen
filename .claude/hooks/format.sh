#!/usr/bin/env bash
# PostToolUse formatter: tidies each file Claude edits, so diffs show logic, not whitespace.
# It never fails the edit: formatting problems are for the linter in CI to report.
f=$(jq -r '.tool_input.file_path // ""')
case "$f" in
  *.cs) sln=$(ls ./*.sln ./*.slnx 2>/dev/null | head -n1)
        [[ -n "$sln" ]] && dotnet format "$sln" --include "$f" >/dev/null 2>&1 ;;
esac
exit 0
