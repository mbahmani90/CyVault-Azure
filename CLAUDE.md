# CyVault

KMP banking-style app (Android + iOS) with an Azure Functions backend in `azure-backend/`.

## Agent team

The main session is the **lead**: it talks to the user, plans, hands each piece of work to one sub-agent,
checks what comes back, and commits or opens a PR only when the user says so.
Diagram: `C:/claude-kits/kmp/skills/kmp-guides/guides/ai-agent-team.svg`.

| Work | Sub-agent |
|---|---|
| App feature code: DTOs, Ktor calls, mappers, repositories, use cases, ViewModels, Compose screens, navigation and DI wiring, strings, theme tokens, feature tests | `kmp:kmp-feature` |
| Build files: version catalog, dependencies, new modules, verification checksums, `gradle.properties` | `kmp:gradle-build` |
| CI/CD: `.github/workflows`, Azure Pipelines, lint, Sonar, E2E jobs, releases, failing CI | `kmp:ci-cd` |
| Backend: `azure-backend/` Functions, Storage, Key Vault, Entra, assistant (OpenAI, AI Search, evals), Bicep, azd | `azure:azure-backend` |

How the lead hands work out:
- **One feature, one brief.** Name the feature and its doc, say what done looks like, and list the files or
  screens involved. The sub-agent starts with none of this conversation.
- **Feature docs** in `docs/features/`: `cards.md`, `home.md`, `assistant.md`, `auth.md`. `kmp-feature` reads the
  one named in the brief first. Cards, home and assistant are packages inside `:feature:vault`, not modules.
- **Sub-agents never call each other.** When `kmp-feature` reports it needs a dependency or an endpoint, the lead
  gives that to `gradle-build` or `azure-backend` first, then sends `kmp-feature` back with the result.
- **Order across layers:** backend endpoint → build change → feature code → CI.
- **Parallel only when files don't overlap.** Two features that touch different packages can run at once, each
  in its own session and worktree. Anything in `:feature:vault`'s shared `card/` or `di/` goes one at a time.
- **Small changes stay with the lead**: a one-line fix or a question doesn't need a sub-agent.
- **Check before reporting.** Read the sub-agent's diff and test results; a report alone isn't proof.
- **Nothing is committed or pushed** by a sub-agent.
