#!/usr/bin/env bash
# run_checks.sh: the mechanical half of the quality-check skill.
#
# Detects the repo's stack and runs every check it can: build with warnings as
# errors, formatting, strict linting, type checks, tests, infrastructure linters,
# secret scan, test-integrity scan and diff size. It also checks that the strict
# settings themselves are switched on.
#
# Usage: run_checks.sh [base-branch]     (default: main)
# Output: one line per check: PASS, FAIL, WARN or SKIP (tool or stack not present).
# Exit:   1 if any check FAILs, else 0. Full logs are kept in a temp folder.
#
# Requires: bash, git. Every other tool is optional: a missing tool is reported
# as SKIP, never silently treated as a pass.

set -uo pipefail   # no -e: one failing check must not stop the others

BASE="${1:-main}"
ROOT="$(git rev-parse --show-toplevel 2>/dev/null)" || { echo "Not inside a git repository" >&2; exit 2; }
cd "$ROOT"
LOG_DIR="$(mktemp -d "${TMPDIR:-/tmp}/quality-check.XXXXXX")"

FAILS=0
has() { command -v "$1" >/dev/null 2>&1; }
report() { printf '%-5s %-34s %s\n' "$1" "$2" "${3:-}"; [[ "$1" == FAIL ]] && FAILS=$((FAILS + 1)); return 0; }

# run NAME COMMAND...: runs a check, keeps its log, shows the tail on failure.
run() {
  local name="$1"; shift
  local log="$LOG_DIR/${name// /_}.log"
  if "$@" >"$log" 2>&1; then
    report PASS "$name"
  else
    report FAIL "$name" "log: $log"
    tail -n 15 "$log" | sed 's/^/        /'
  fi
}

# strict NAME FILE PATTERN: a WARN when a strictness setting is missing.
# WHY: a linter that isn't strict passes code it should catch.
strict() {
  local name="$1" file="$2" pattern="$3"
  if [[ -n "$file" ]] && grep -Eq "$pattern" $file 2>/dev/null; then
    report PASS "$name"
  else
    report WARN "$name" "not set: expected /$pattern/ in ${file:-config}"
  fi
}

echo "quality-check in $ROOT (base: $BASE)"
echo

# ---------- .NET ----------
SLN="$(ls ./*.slnx ./*.sln 2>/dev/null | head -n1)"
if [[ -n "$SLN" ]]; then
  echo "[.NET] $SLN"
  if has dotnet; then
    run "dotnet build (warnings as errors)" dotnet build "$SLN" -warnaserror -nologo
    run "dotnet format (no changes)"        dotnet format "$SLN" --verify-no-changes
    run "dotnet test"                       dotnet test "$SLN" --nologo
  else
    report SKIP "dotnet build/format/test" "dotnet not installed"
  fi
  PROPS="$(ls Directory.Build.props src/*/*.csproj 2>/dev/null | tr '\n' ' ')"
  strict "config: TreatWarningsAsErrors" "$PROPS" '<TreatWarningsAsErrors>true'
  strict "config: nullable reference types" "$PROPS" '<Nullable>enable'
  echo
fi

# ---------- Python ----------
if [[ -f pyproject.toml || -f requirements.txt || -n "$(git ls-files '*.py' | head -n1)" ]]; then
  echo "[Python]"
  if has ruff; then
    run "ruff check"          ruff check .
    run "ruff format --check" ruff format --check .
  else
    report SKIP "ruff" "ruff not installed"
  fi
  if has mypy; then
    run "mypy" mypy .
  else
    report SKIP "mypy" "mypy not installed"
  fi
  strict "config: mypy strict" "$(ls pyproject.toml mypy.ini setup.cfg 2>/dev/null | tr '\n' ' ')" 'strict *= *true|^strict$'
  if has pytest; then
    # pytest exit code 5 means "no tests collected": that's a failure, not a pass.
    run "pytest" pytest -q
  else
    report SKIP "pytest" "pytest not installed"
  fi
  echo
fi

# ---------- Node / TypeScript ----------
if [[ -f package.json ]]; then
  echo "[Node]"
  if has npm; then
    if [[ -f tsconfig.json ]]; then
      run "tsc --noEmit" npx --no-install tsc --noEmit
    fi
    if grep -q '"lint"' package.json; then run "npm run lint" npm run lint --silent; fi
    if grep -q '"test"' package.json; then
      # CI=true makes Vitest and Jest run once instead of watching.
      run "npm test" env CI=true npm test --silent
    else
      report FAIL "npm test" "no test script in package.json"
    fi
  else
    report SKIP "node checks" "npm not installed"
  fi
  strict "config: TypeScript strict" "$(ls tsconfig*.json 2>/dev/null | tr '\n' ' ')" '"strict" *: *true'
  strict "config: no-explicit-any" "$(ls eslint.config.* .eslintrc* 2>/dev/null | tr '\n' ' ')" 'no-explicit-any'
  echo
fi

# ---------- Infrastructure and scripts ----------
INFRA=0
if [[ -f template.yaml ]]; then
  INFRA=1
  if has cfn-lint; then run "cfn-lint template.yaml" cfn-lint template.yaml; else report SKIP "cfn-lint" "not installed"; fi
  if has checkov; then run "checkov template.yaml" checkov -f template.yaml --quiet --compact; else report SKIP "checkov" "not installed"; fi
fi
BICEP="$(git ls-files '*.bicep' | tr '\n' ' ')"
if [[ -n "$BICEP" ]]; then
  INFRA=1
  if has az; then
    for f in $BICEP; do run "bicep build $f" az bicep build --file "$f" --stdout; done
  else
    report SKIP "bicep build" "az not installed"
  fi
fi
if [[ -d .github/workflows ]]; then
  INFRA=1
  if has actionlint; then run "actionlint" actionlint; else report SKIP "actionlint" "not installed"; fi
fi
SH_FILES="$(git ls-files '*.sh' | tr '\n' ' ')"
if [[ -n "$SH_FILES" ]]; then
  INFRA=1
  if has shellcheck; then
    # shellcheck disable=SC2086
    run "shellcheck" shellcheck $SH_FILES
  else
    # Syntax check at least, so a broken hook never goes unnoticed.
    run "bash -n (shellcheck not installed)" bash -c 'for f in "$@"; do bash -n "$f" || exit 1; done' _ $SH_FILES
  fi
fi
[[ $INFRA == 1 ]] && echo

# ---------- Changes on this branch ----------
echo "[Changes since $BASE]"
if git rev-parse --verify --quiet "$BASE" >/dev/null; then
  RANGE="$BASE...HEAD"
  # Include uncommitted work too, so the check matches what you're about to commit.
  DIFF="$( { git diff "$RANGE"; git diff HEAD; } 2>/dev/null )"
  ADDED="$(printf '%s\n' "$DIFF" | grep -E '^\+[^+]' || true)"

  # Secrets: gitleaks when available, else a pattern scan of added lines.
  if has gitleaks; then
    run "gitleaks" gitleaks detect --no-banner --redact
  else
    HITS="$(printf '%s\n' "$ADDED" | grep -Ei 'AKIA[0-9A-Z]{16}|-----BEGIN [A-Z ]*PRIVATE KEY|(password|secret|api_?key|token)[A-Za-z_]* *[:=] *["'\''][^"'\''${}<>]{8,}' || true)"
    if [[ -n "$HITS" ]]; then report FAIL "secret patterns in added lines" "$(printf '%s\n' "$HITS" | head -n3)"
    else report PASS "secret patterns in added lines" "(gitleaks not installed: pattern scan only)"; fi
  fi

  # Test integrity: tests skipped, focused or deleted on this branch.
  # WHY: the most common way an agent "fixes" a failing test is to switch it off.
  SKIPS="$(printf '%s\n' "$ADDED" | grep -E 'Fact\(Skip|Theory\(Skip|pytest\.mark\.(skip|xfail)|@unittest\.skip|\b(it|test|describe)\.(skip|only|todo)\(|\bx(it|describe)\(' || true)"
  if [[ -n "$SKIPS" ]]; then report FAIL "tests skipped or focused" "$(printf '%s\n' "$SKIPS" | head -n3)"
  else report PASS "tests skipped or focused"; fi
  DELETED="$(git diff --name-status "$RANGE" | awk '$1=="D"{print $2}' | grep -Ei 'test' || true)"
  if [[ -n "$DELETED" ]]; then report WARN "test files deleted" "$(printf '%s ' $DELETED)"
  else report PASS "test files deleted" "none"; fi

  # Tests changed alongside code: code changes with no test changes deserve a look.
  CHANGED="$(git diff --name-only "$RANGE")"
  CODE="$(printf '%s\n' "$CHANGED" | grep -Ev '(^|/)(tests?|__tests__|e2e)/|[._-](test|spec)\.|Tests?\b|\.md$|^docs/|^\.github/|^\.claude/' | grep -E '\.(cs|py|ts|tsx|js|sql|bicep)$' || true)"
  TESTS="$(printf '%s\n' "$CHANGED" | grep -E '(^|/)(tests?|__tests__|e2e)/|[._-](test|spec)\.|Tests?\b' || true)"
  if [[ -n "$CODE" && -z "$TESTS" ]]; then report WARN "code changed without test changes" "$(printf '%s ' $CODE | cut -c1-120)"
  else report PASS "code changed without test changes"; fi

  # Size: big diffs are where review misses things.
  LINES="$(git diff --numstat "$RANGE" | awk '{s+=$1+$2} END{print s+0}')"
  if (( LINES > 600 )); then report WARN "diff size" "$LINES lines changed: consider splitting"
  else report PASS "diff size" "$LINES lines changed"; fi
else
  report SKIP "branch checks" "base branch '$BASE' not found"
fi

echo
if (( FAILS > 0 )); then echo "RESULT: $FAILS check(s) failed. Logs: $LOG_DIR"; exit 1; fi
echo "RESULT: no failures. Logs: $LOG_DIR"
exit 0
