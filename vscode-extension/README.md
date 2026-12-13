# T-SQL Analyzer for VS Code

Catch T-SQL mistakes **as you type**. This extension analyzes your `.sql` files in
real time and highlights design, naming, and performance issues right in the
editor — no build step required.

[Demo video - 3 minutes](https://www.youtube.com/watch?v=yW20lGyGYQI)

![diagnostics screenshot](https://raw.githubusercontent.com/ErikEJ/SqlServer.Rules/master/vscode-extension/images/screenshot.png)

## Features

- **Live squiggles** — problems appear while you edit, just like compiler errors
- **140+ built-in rules** — covering design best practices, naming conventions,
  and performance pitfalls
- **Hover for details** — hover over any squiggle to see the rule id, a plain
  English description, and a link to the full documentation
- **Zero configuration** — works out of the box with sensible defaults
- **Customizable** — disable individual rules, promote warnings to errors, or
  target a specific SQL Server version
- **Status bar indicator** — shows when analysis is running

## Getting Started

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
   (or later).
2. Install this extension from the VS Code Marketplace.
3. Open any `.sql` file — analysis starts automatically.

That's it. The analyzer tooling is downloaded automatically on first use; there is
nothing else to install.

## Customizing Rules

All rules are **enabled** by default. You can fine-tune them in
**Settings** using a simple expression:

| What you want | Expression |
| --- | --- |
| Disable a single rule | `-SqlServer.Rules.SRD0004` |
| Disable all naming rules | `-SqlServer.Rules.SRN*` |
| Promote a rule to an error | `+!SqlServer.Rules.SRN0005` |
| Combine several | `-SqlServer.Rules.SRD0004;+!SqlServer.Rules.SRN0005` |

Browse the full rule catalogue at
[github.com/ErikEJ/SqlServer.Rules/docs](https://github.com/ErikEJ/SqlServer.Rules/tree/master/docs).

### EditorConfig severity

The analyzer discovers per-rule severity settings from the `.editorconfig` applicable to each SQL file:

```ini
[*.sql]
sqlserver_rules.srd0006.severity = none
sqlserver_rules.srn0007.severity = error
```

Supported values are `none`, `warning` and `error`. The VS Code `rules` setting takes precedence over EditorConfig. Native SQL Project builds do not consume these severity settings for either Microsoft or SqlServer.Rules rules; configure native project rule settings or run the CLI with `--editorconfig` in CI for the SqlServer.Rules severity policy.

## Settings

| Setting | Default | Description |
| --- | --- | --- |
| `tsqlAnalyzer.enable` | `true` | Turn live analysis on or off. |
| `tsqlAnalyzer.rules` | *(all enabled)* | Rules expression (see above). |
| `tsqlAnalyzer.sqlVersion` | `Sql170` | Target SQL Server version (`Sql160`, `Sql170`, `SqlAzure`, `SqlDwUnified`, …). |
| `tsqlAnalyzer.debounceMs` | `400` | Milliseconds to wait after the last keystroke before analyzing. |
| `tsqlAnalyzer.additionalAnalyzers` | | Extra analyzer `.dll` paths to load (advanced). |
| `tsqlAnalyzer.serverPath` | | Path to a local analyzer build (advanced — leave empty to use the published package). |

## Commands

Open the Command Palette (`Ctrl+Shift+P` / `Cmd+Shift+P`) and type **T-SQL Analyzer**:

- **T-SQL Analyzer: Analyze Active File** — run analysis on demand.
- **T-SQL Analyzer: Restart Analysis Server** — restart the background analyzer
  process (useful after updating settings).

## MCP Server

This extension also contributes the **T-SQL Analyzer** as an
[MCP server](https://code.visualstudio.com/docs/copilot/chat/mcp-servers), so you
can get feedback on your SQL code directly from **GitHub Copilot Chat**. It appears
automatically in the MCP server list — start it from there to enable the analyzer
tools in agent mode. No manual configuration is required (the MCP server is the
same analyzer tooling downloaded on first use, and requires VS Code 1.101+ and the .NET 10 SDK).

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later.

## Building from Source

```bash
npm install
npm run compile
npm run package   # produces tsqlanalyzer.vsix
```
