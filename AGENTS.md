## Coding philosophy

### Maintainability

Code should be easy to change later.

- Prefer the simplest version that works. Remove code and options nobody uses.
- Don't add features, settings or abstractions that weren't asked for.
- Keep files small enough to check by hand. Put shared code in one place.

### Correctness

Code should do what it says, and we should know that it does.

- Run a change before calling it done. Say plainly what was tested and what wasn't.
- A failed check is a finding. Fix the cause, don't loosen the check.
- A result without a window is not a result in the normal game. Say which one it is.

### Navigation

Anyone should find what they need quickly, and read a file from top to bottom.

- Order each file the way it runs, with section headers.
- Start each file with a short note on what it does. Write comments in short, plain sentences that say why.
- Use names that say what a thing is or does.
- `mod/`, `generator/` and `model/` each have a `README.md`. Read it before changing that folder, and update it when the change makes it wrong.

### Ask first

- Never change or delete recordings or datasets without asking.
- Commit only when asked.

## Agent skills

### Issue tracker

Issues and specs live in GitHub Issues on `jcebermudo/terrabot`, through the `gh` CLI. The repo is public, so issues are too. See `docs/agents/issue-tracker.md`.

Open an issue only when the owner asks. When you find a bug or a task that won't be done now, suggest an issue for it.

### Domain docs

Single-context: one `GLOSSARY.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.
