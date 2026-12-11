# AI coding assistants

NetWasm.UI is new, so AI models have not seen it in training. Without help, a coding agent writes
Blazor code, reads signals where they never update, or adds packages that need reflection. This
page shows how to give an agent the current docs. Use one source or combine them:

| Source | What it is | Best for |
|---|---|---|
| [`AGENTS.md`](#agentsmd-in-new-projects) | A short rules file in every project from `dotnet new` | Every project, automatically |
| [Agent skill](#the-agent-skill) | `skills/netwasm-ui/SKILL.md`: the essentials with examples | Agents that load skills (GitHub Copilot, Claude Code) |
| [Context7](#context7) | The docs and samples, searchable over MCP | Agents with MCP; looking up a specific API |
| [`llms.txt`](#llmstxt-and-llms-fulltxt) | An index of the guides, and all of them in one file | Chat tools, or pasting the docs into a prompt |

## `AGENTS.md` in new projects

`dotnet new netwasm-ui`, `netwasm-ui-hosted` and `netwasm-ui-lib` create an `AGENTS.md` in the
project root. GitHub Copilot, Codex, Cursor and other agents that read `AGENTS.md` pick it up
without any setup. It lists the rules agents most often get wrong (`Build` runs once, only `@if`,
`@switch` and `@foreach` in templates, `@prop` for inputs that change, no reflection), the commands for the
project, and links to `llms-full.txt` and the skill.

Edit it like any other project file: add your own conventions below the NetWasm.UI rules. For
Claude Code, which reads `CLAUDE.md`, create a `CLAUDE.md` that contains `@AGENTS.md`.

## The agent skill

[`skills/netwasm-ui/SKILL.md`](../skills/netwasm-ui/SKILL.md) is the essentials on one page: the
core model, `.nwui` syntax and its rules, components in C#, state, services, async data, forms,
routing, NetWasm constraints and a checklist for "it does not update". The agent loads it when a
task involves NetWasm.UI.

Copy the `skills/netwasm-ui` folder into your project:

| Agent | Folder |
|---|---|
| GitHub Copilot (CLI, coding agent, VS Code) | `.github/skills/netwasm-ui/` |
| Claude Code | `.claude/skills/netwasm-ui/` |

Or put it in your user folder (`~/.copilot/skills/` or `~/.claude/skills/`) to use it in every
project. The skill follows the framework, so copy it again when you upgrade the packages.

## Context7

[Context7](https://context7.com) indexes this repository (`docs`, `samples`, `site/Demos` and the
skill, `.nwui` files included) and serves it to agents over MCP. The agent searches for what the
task needs instead of loading everything, and gets the current version of the docs.

1. Add the Context7 MCP server to your agent; see the
   [Context7 installation guide](https://github.com/upstash/context7#installation). The remote
   server is `https://mcp.context7.com/mcp`.
2. Ask for the docs in a prompt, for example: "Add a settings page with a form. Use context7 for
   NetWasm.UI."

[`context7.json`](../context7.json) in the repository root chooses what is indexed and adds rules
that Context7 returns with every answer.

## `llms.txt` and `llms-full.txt`

The website publishes two files in the [llms.txt](https://llmstxt.org) format:

- [llms.txt](https://matengo.github.io/NetWasm.UI/llms.txt): a short summary, the rules, and a link
  to each guide as raw Markdown. An agent with web access reads it and fetches the guides it needs.
- [llms-full.txt](https://matengo.github.io/NetWasm.UI/llms-full.txt): the README and every guide in
  one file (about 230 KB). Attach it to a chat, or give its URL to a tool that fetches documents.

Both are rebuilt from `main` whenever the docs change.

## Tips

- Name the framework in the prompt ("NetWasm.UI, not Blazor"). Agents that see `.razor`-like
  syntax otherwise reach for Blazor APIs such as `OnInitialized` or `StateHasChanged`.
- Let the agent build and run the app: `dotnet build` shows generator errors (`NWUI001`–`NWUI003`)
  at the `.nwui` line, and [`NwUi.Testing`](testing.md) tests run without a browser.
- When something does not update, point the agent at
  [the checklist in the skill](../skills/netwasm-ui/SKILL.md#when-something-does-not-update).
