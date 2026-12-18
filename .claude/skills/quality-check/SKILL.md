---
name: quality-check
description: Check the quality of the code on the current branch. Runs strict build, lint, type, test, infrastructure and secret checks, then a mutation spot-check and a review of test quality. Use before /check-milestone or a pull request, or when asked to check code quality.
argument-hint: "[base branch, default main]"
---

# Quality check

Two halves. A script runs every mechanical check the same way every time. You then do the checks that need judgement: whether the tests would actually catch a bug, and whether the code has the problems linters miss. Report what you found. Don't fix anything unless the user asks.

## 1. Run the mechanical checks

Run the script in this skill's folder against the base branch ($ARGUMENTS, or `main` if empty):

```bash
bash <this skill's base directory>/scripts/run_checks.sh <base>
```

It detects the stack (.NET, Python, Node, SAM, Bicep, GitHub workflows, shell scripts) and reports each check as PASS, FAIL, WARN or SKIP:

- **FAIL:** a build, format, lint, type or test failure; a secret pattern in added lines; a test skipped or focused on this branch.
- **WARN:** a strictness setting switched off (warnings as errors, mypy strict, TypeScript strict, no-explicit-any), test files deleted, code changed with no test changes, or a diff over 600 lines.
- **SKIP:** the tool isn't installed. Never count a SKIP as a pass. Say which tools are missing and how to install them.

Show the script's output. For each FAIL, read its log and explain the cause in a sentence.

## 2. Did the tests come first?

Run `git log --reverse --name-only <base>..HEAD` and look at the order in which test files and code files arrived. Report whether tests were written before or with the code, or only afterwards. This is an observation, not a failure: note it so the user can see the habit over time.

## 3. Mutation spot-check: would the tests catch a bug?

A test that has never failed proves nothing. Prove that a few do.

1. **Only on a clean working tree.** Run `git status --porcelain`. If anything is uncommitted, skip this step and say so. Never stash or discard the user's work.
2. Pick up to **two** functions with real logic that this branch changed (business rules, a claim or upsert, a validation, a calculation). Skip trivial code.
3. For each one, make **one** small deliberate fault: flip a comparison, change a boundary by one, remove a condition, or return early.
4. Run only the tests that cover it, and record whether at least one failed.
5. Restore the file with `git checkout -- <file>`, then run `git status --porcelain` to confirm the tree is clean again. Do this even if the test run errored.
6. If no test failed, that's a **FAIL**: the tests don't protect that function. Say which fault survived.

## 4. Review what linters can't see

Read the branch diff (`git diff <base>...HEAD`) and look for these. Report each with file and line, and only things you actually found:

- **Weak tests:** a test that mocks the very thing it tests; assertions that only check "not null" or "no exception"; tests with no assertion; expected values copied from the code's own output.
- **Swallowed errors:** a catch-all that logs and carries on, or an empty catch block.
- **Security:** secrets or tokens in code or logs; wildcard IAM actions or resources; a public endpoint with no auth or rate limit; CI with broader permissions than it needs.
- **Plan drift:** anything that contradicts `docs/ROADMAP.md` or `docs/DECISIONS.md`, or files changed outside the ones the milestone named.
- **Missing WHY comments:** non-obvious choices (a timeout value, a retry rule, a lock, a magic number) with no comment saying why.

## 5. Report

Finish with:

1. A table: check, result (PASS, FAIL, WARN, SKIP), one-line detail. Include the script's checks and your own (tests-first, mutation spot-check, review findings).
2. A verdict: **ready** (no FAILs) or **fix first**, with the top three fixes in order.
3. If `docs/AGENT_LOG.md` shows the same kind of failure in an earlier milestone, propose a one-line rule for `CLAUDE.md` so it doesn't happen again (the Act step). Propose it; don't add it.

Never describe a check as passing without its output, and never weaken, skip or delete a test to make a check pass.
