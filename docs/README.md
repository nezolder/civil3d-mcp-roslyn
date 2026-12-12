# Documentation

Start with the [README](../README.md) for what the project is and how to install it.

## Using the server

| Document | What it covers |
| --- | --- |
| [INSTALL.md](INSTALL.md) | Installing from the release package, connecting AI clients, updating, building from source, folders, environment variables, several Civil 3D instances |
| [USAGE.md](USAGE.md) | The working order for assistants: status, target drawing, write inputs, receipt, readback, errors. The server serves this text itself (`civil3d_skills`, `action: "guide"`) |
| [RECIPES.md](RECIPES.md) | Every recipe in the catalogue, by category |
| [SKILL_CATALOG.md](SKILL_CATALOG.md) | How recipes are found and run by name, their metadata, the task guides, the API lookup |
| [ENGINEERING_SKILLS.md](ENGINEERING_SKILLS.md) | Engineering workflows, limits and upstream attribution |
| [TEMPLATES.md](TEMPLATES.md) | Style and code discovery, project-specific names, measurement and plot units, local validation |
| [CORRIDOR_CODES.md](CORRIDOR_CODES.md) | Discover point, link and shape codes from templates, assemblies and built geometry, including different labels on each side |

## Reference

| Document | What it covers |
| --- | --- |
| [SCRIPTING.md](SCRIPTING.md) | What a script can use and return: globals, type names, result limits, pictures, reading another drawing, the offline compile check |
| [WRITE_SAFETY.md](WRITE_SAFETY.md) | What `civil3d_execute` does around a write: safety inputs, receipt, backup copies, change list, preview, journal, idempotency key |
| [ERRORS.md](ERRORS.md) | Structured errors, time limit and cancelling, a call that cannot start, a stuck operation |
| [SECURITY.md](SECURITY.md) | Script guard, session token, the local connection, audit log |

## Testing and evidence

| Document | What it covers |
| --- | --- |
| [LIVE_SMOKE.md](LIVE_SMOKE.md) | The one-command live test on a generated drawing |
| [validation/](validation/README.md) | Records of the live tests in Civil 3D, one file per test |
| [../PROJECT_STATUS.md](../PROJECT_STATUS.md) | Current state and how far each part is proven |
| [../CHANGELOG.md](../CHANGELOG.md) | Dated history with the evidence of each change |
| [../CONTRIBUTING.md](../CONTRIBUTING.md) | Checks before a pull request, rules for live tests, releases |
| [../benchmark/README.md](../benchmark/README.md) | Measurement harness for comparing builds |
