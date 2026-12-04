## Graphify

Start codebase discovery with Graphify before broad searches or reading multiple source files. Use the CLI directly for this workflow. Load the bundled Graphify skill when the user explicitly invokes it or asks for a Graphify workflow beyond the commands below. Pass these instructions to any agent you delegate codebase exploration to.

1. From the repository root, run `graphify query "<focused question>" --budget 600`. Use `--seed` with a known symbol or file path, `graphify explain` for one symbol, and `graphify path` to trace a relationship. Use the command output to locate source lines.
2. If output is truncated, narrow the seed or traversal depth before raising the budget. Read the relevant source ranges to verify findings. Use a targeted `rg` search if the graph misses something. Reserve the full graph and report for architecture overviews.
3. Run `graphify update .` if the graph is stale for the code you are tracing or after changing code relationships. If the graph is missing, run `graphify extract . --code-only` once. Use `graphify` from PATH or `.\.graphify-tools\bin\graphify.exe` from the workspace-local Windows install. See the README for setup. If Graphify is unavailable, continue with targeted source searches.
