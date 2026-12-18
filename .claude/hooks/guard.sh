#!/usr/bin/env bash
# PreToolUse guard for Bash. Claude Code sends the tool call as JSON on stdin.
# Exit 2 blocks the command and shows stderr to Claude, so it can change course.
cmd=$(jq -r '.tool_input.command // ""')

# WHY: changes reach main only through a reviewed PR.
if printf '%s' "$cmd" | grep -Eq 'git push[^|;&]*\bmain\b'; then
  echo "Blocked: push the milestone branch and open a PR instead of pushing to main." >&2
  exit 2
fi

# WHY: anything printed in a session is saved in the local transcript in plain text.
if printf '%s' "$cmd" | grep -Eq -- '--with-decryption|(cat|less|head|tail)[^|;&]*\.env(\s|$)'; then
  echo "Blocked: this would print a secret into the session transcript." >&2
  exit 2
fi
exit 0
