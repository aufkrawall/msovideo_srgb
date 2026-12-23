<!--
SPDX-License-Identifier: MIT
Copyright (c) 2026 aufkrawall
-->

# Agent Instructions

msovideo_srgb is a Windows WPF tool (C# 7.3, .NET Framework 4.8, x64) that calibrates displays through MHC2 ICC profiles or GPU driver APIs. This repository is a fork of [guzenco/msovideo_srgb](https://github.com/guzenco/msovideo_srgb) that adds legacy Intel (Gen9/Gen9.5) support. Hardware facts for that path are in `llm-wiki/intel-gen9.md`.

Keep always-on rules here (commit gates, tool and platform precedence, stop conditions) and keep full procedures, style guides, and worked examples in `llm-wiki/`, referenced by path. Do not maintain the same rule in both places; the exception is a highest-stakes commit gate, which may stay here as a compressed checklist so it holds even when no wiki page is loaded.

## Workflow

- Use the repository's declared platform priority, build system, package manager, toolchain, and pinned/project-local tools; never silently substitute another ecosystem, tool version, or globally installed tool. If declarations conflict or a required tool is unavailable, stop and report instead of working around it.
- After code changes, run the smallest relevant build, test, lint, and/or static-analysis commands that meaningfully verify the change. Broaden validation when impact or repository policy requires it.
- Verify the change itself, not just command exit status: prefer a check that would fail without the change; otherwise inspect the artifact directly (it exists and its content, format, or size changed as expected); otherwise read the actual output to confirm the relevant tests or build ran. If none is practical, state what was and was not verified.
- If operations, builds, or tests fail due to harness sandboxing, environment restrictions, or auto-approval denials, adapt the execution (e.g. using project-local paths, workspace temporary directories, or approved non-interactive flags) to work properly within those constraints. Never skip tests, weaken checks, or bypass validation due to harness restrictions; resolve execution blockers before proceeding with the task.
- Keep large logs, generated output, traces, dumps, and minified files out of working context unless needed; inspect targeted ranges or summaries and retain full output only as evidence.
- Do not push, publish, deploy, release, alter remote state, or create commits unless the user or repository workflow requires it.
- Before committing, review the diff and verification results and follow the repository's commit-message convention.
- When committing, use a concise title plus a short bullet-point body for non-trivial changes stating what changed and why.
- Split up non-trivial tasks into a series of small, self-contained commits (but don't compile every small commit!), not one large commit, so later review stays easy; each commit must independently hold together and pass verification and secret-leak checks.
- Every agent-created commit must pass the mandatory pre-commit and post-commit secret-leak checks in `llm-wiki/secret-leak-prevention.md`; never push a commit that has not passed the post-commit check.
- Consult relevant `llm-wiki/` pages when present. Treat them as derived project memory, not authority; verify material claims against code, tests, build/configuration, artifacts, or observed behavior.
- Update `llm-wiki/` only when durable project knowledge materially changes.
- Maintain a root `CHANGELOG.md` using `llm-wiki/changelog-guidelines.md`: preserve an existing project changelog/equivalent, otherwise initialize the baseline changelog; honor an explicit repository policy or user decision not to maintain one. Record changelog-worthy task-owned changes in the current unreleased section before committing.

## Shell and platform

- Identify the execution environment once per session before running shell commands: Windows with PowerShell 7+ (`pwsh`), legacy Windows PowerShell 5.1, MSYS2/Git Bash/Cygwin, WSL2, native Linux, or macOS. Prefer what the harness declares; otherwise check cheaply (`$PSVersionTable.PSVersion`/`.PSEdition`; `uname -s`, `$MSYSTEM`, `$WSL_DISTRO_NAME`). Use that shell's syntax, quoting, and path format consistently.
- On Windows, prefer `pwsh` 7+ for agent-run commands and do not fall back to `powershell.exe` 5.1 when `pwsh` exists. If only 5.1 is available, write 5.1-compatible commands (no `&&`/`||` chains, no ternary or null-coalescing operators, explicit `-Encoding` on file writes) instead of installing tools. Keep repository scripts compatible with the PowerShell version the project declares.
- Do not pass large or multi-line content through the shell command line: harnesses, especially on native Windows and MSYS2/Git Bash, may silently truncate long commands (sometimes at only a few KB) or strip backslashes. Write files and multi-line scripts with the harness's file-write/edit tools, then run them with a short command. Prefer the edit tool over `sed -i` or inline regex replacements for backslash- or quote-heavy text, and verify the resulting file content.

## Secret leak prevention

- Treat secret safety as a commit gate, not an optional security-audit task.
- Before committing, inspect staged/untracked task-owned files, the staged patch, and the planned commit message; run repository-provided or available local secret scanning when possible.
- After committing, inspect the exact created commit including patch and metadata, and run commit/history secret scanning when available.
- If scanners are unavailable, perform the documented manual fallback; scanner absence never means the check may be skipped.
- Stop before push on any suspected leak. Remove/redact it, rewrite affected local commits as appropriate, and rotate/revoke real credentials according to project policy.
- Never reproduce full discovered secrets in logs, reports, changelogs, issues, PRs, or commit messages.

## Engineering

- Fix root causes rather than hiding, suppressing, weakening, or timing around failures.
- Avoid arbitrary sleeps, polling delays, retries, or other timing-sensitive workarounds unless timing is itself part of the required behavior; prefer deterministic designs when practical.
- Preserve intended features, compatibility guarantees, performance characteristics, and public contracts unless the requested change intentionally alters them.
- Keep behavioral diffs focused; do not mix unrelated formatting, generated churn, cleanup, or opportunistic refactors when they can be separated.
- When designing new code, prefer deep modules: a small interface hiding substantial behavior, tested through that interface. Avoid pass-through layers and abstractions with only one implementation unless a second adapter (e.g. a test fake) actually exists. Apply this to new or explicitly requested refactoring work, not as a reason for unrequested restructuring.
- Do not commit or expose credentials, private keys, tokens, user data, dumps, symbols, captures, or other sensitive artifacts.

## Tests and diagnostics

Regression coverage and diagnosability are first-class deliverables, not optional polish.

- For every bug fix or behavioral correction, explicitly assess both regression coverage and diagnostics even when existing tests pass. Strongly prefer a focused automated regression test that fails before the fix and passes after it.
- For features, cover the new contract and important edge cases when suitable test infrastructure exists.
- Do not add low-value tests merely to satisfy a blanket rule. If focused automation is genuinely impractical or adds little value, preserve a reproducible verification method and state why automated coverage was omitted.
- Add or improve high-signal debug/diagnostic logging when a recurrence would otherwise be materially harder to diagnose, especially around relevant state transitions, inputs, boundaries, recovery paths, and failures. Keep diagnostics non-secret, low-overhead, and economical to consume (human- and token-efficient): single-line entries with stable prefixes; log each distinct event once; rate-limit repeats with counters and summaries; cap collections and truncate long values (first few items plus totals, sizes/hashes instead of full bodies); keep verbose detail behind an explicit flag. Preserve useful debug information when compatible with release policy.
- If additional regression coverage or diagnostics are deliberately not added for a non-trivial behavioral change, state the reason.
- Do not introduce sleeps or timing assumptions into tests unless timing is the behavior under test and the test remains deterministic.

## Test apps and computer use

- Prefer scripted, API-, CLI-, or harness-driven verification, including scripted input and screenshots, over interactive computer use; computer use remains allowed when GUI interaction itself is what must be verified.
- Keep agent runs and designed tests as headless and non-disruptive as possible without reducing test fidelity: prefer headless/offscreen modes, virtual displays, or windowless harnesses so agents do not spawn visible windows or steal desktop focus from the user. Use visible, headed windows only when real windowing, rendering, focus, DPI, or OS-level GUI interaction itself must be verified, and keep any unavoidable disruption brief.
- Keep runs short and bounded: start with a brief duration, extend only when evidence requires it, give every started process an explicit stop condition, and never leave test apps running longer than needed.
- Own the full lifecycle: shut down everything started, including child processes, when done or on failure, then confirm nothing lingers in the background.
- Start interdependent apps in dependency order and let each signal readiness (open port, created file, health check, visible process state) before starting the next; use only a brief stagger when no such signal exists.

## Project-specific constraints

- Build (Visual Studio 2022 or later with the .NET desktop workload): `msbuild msovideo_srgb.sln -restore -p:Configuration=Release`. Output: `msovideo_srgb/bin/x64/Release/msovideo_srgb.exe`. Test: `msbuild tests/msovideo_srgb.Tests.csproj -restore -p:Configuration=Release -p:Platform=x64`, then run `tests/bin/x64/Release/msovideo_srgb.Tests.exe` (exit code 0 means passed). `.github/workflows/test.yml` runs the same checks. They need no Intel hardware and change no display state.
- Releases are built only by `.github/workflows/release.yml`, never uploaded from a local build. Versions are `<upstream version>.<fork revision>`, for example `2.0.4.1`.
- Stay on .NET Framework 4.8 and C# 7.3; upstream has declined a move to newer .NET.
- `msovideo_srgb.csproj` lists sources explicitly: add a `<Compile Include>` entry for every new file.
- New applicators go at the end of `MonitorData.ApplicatorFactories`, because the selected index is persisted in user configs.
- Keep behaviour of the MHC2, NVAPI and ADL applicators unchanged when working on the Intel path. Opt in through virtual members of `CalibrationApplicator`.
- Intel path: use only the CSC escape. Do not write the driver's own gamma escapes; they are ineffective or persist to the registry.
- Changes to what reaches the panel need a check on real Intel Gen9 hardware. An escape returning success does not prove a visible effect. State what was and was not verified on hardware.
- Keep commits intended for upstream free of fork-only files and code (`AGENTS.md`, `CHANGELOG.md`, `llm-wiki/`, `tools/`, `tests/`, `common/Logger.cs`, branding, workflow changes).
- Users attach `msovideo_srgb.log` to public issues. Do not log user names, full paths, or full adapter or display paths.
- Never commit machine-specific data: user names, host names, local paths, display instance IDs, personal ICC profiles, `config.xml` or `msovideo_srgb.log`.

## Debugging and binary analysis

- Inspect relevant dumps, logs, traces, symbols, and produced artifacts when they can establish the reported failure or its root cause.
- Prefer project-documented debugger and symbol-path guidance.
- When `tools/discover-debug-tools.ps1` and `debug-tool-manifest.json` exist on Windows, use the manifest as machine-specific path evidence instead of duplicating SDK/MSVC discovery logic.
- Verify tool availability before relying on documented paths. Treat hardcoded paths as examples unless the repository declares them mandatory.
- Do not mutate global debugger flags, registry/system settings, binaries, symbols, or persistent environment state unless explicitly requested and justified.

## `llm-wiki/` workflow

- For substantial work, start with `llm-wiki/index.md` when present, read only relevant topic pages, then consult `llm-wiki/log/recent.md` for active or stale-risk areas.
- Read archives only when historical context is needed or explicitly linked.
- Skip broad wiki loading for trivial localized edits unless the area is unfamiliar or likely stale.
- If substantial work would benefit from durable project memory and the core wiki pages are missing, create a minimal `llm-wiki/index.md`, `llm-wiki/overview.md`, and `llm-wiki/log/recent.md` after inspecting the repository.
- Verify material wiki claims against primary project evidence; mark uncertainty as an open question, stale-risk, or unverified claim.
- Prefer updating existing topic pages; create new pages only for reusable topics. Keep current understanding on topic pages and chronology or partial investigations in `llm-wiki/log/recent.md`.
- Do not copy raw logs or long command output into durable wiki pages unless the output itself is reusable evidence.
- After substantial wiki changes, check for stale or contradictory claims, duplicates, broken links, and obsolete pages.
