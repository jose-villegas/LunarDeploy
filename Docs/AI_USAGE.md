# AI Usage Log

Tool: **Claude Code (Claude Opus 5)**. Entries are added as the work happens.

| # | Where | How | Why |
|---|-------|-----|-----|
| 1 | Repo setup | Copied my usual Unity repo conventions; created the project via CLI | Faster setup, no hand-edited settings |
| 2 | Unity CLI tooling | Set up Unity's official CLI, Pipeline package and Claude Code plugin; turned setup scripts into CLI commands | Compile, test and edit scenes from the terminal, even with the editor open |
| 3 | `Docs/DESIGN.md` | Drafted the design from my direction (ECS bullet hell); diagrams checked with mermaid-cli | Get the plan reviewable before coding |
| 4 | Code review and bug fixing (ongoing) | Project agents review each milestone (code, performance, tests) and help debug; I check every finding before applying it | Catches bugs and hot-path costs early; faster debugging |
| 5 | Code-quality gates | Ported my style audit (incl. cognitive complexity) and git hooks from my usual Unity setup, adapted to this repo; fixed what it flagged | Keeps methods readable and cuts review load |
| 6 | Code generation | Game code, tests and tooling generated with Claude Code from my direction; I reviewed and merged each milestone | Faster delivery; my time went to design and review |
| 7 | Asset generation | Neon sprites (ships, bullets, sparks, pickups, UI frame) and the sound effects (synthesized: shot, kill, hit, life lost, heal, power up, game over, victory) made by generated Python scripts from my art direction | The art is geometric shapes and the sounds simple arcade synths, so scripts give a consistent style with no art or audio time and no licensing |
