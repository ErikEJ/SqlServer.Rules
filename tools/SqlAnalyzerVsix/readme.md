[marketplace]: <https://marketplace.visualstudio.com/items?itemName=ErikEJ.TSqlAnalyzer>
[vsixgallery]: <http://www.vsixgallery.com/extension/SqlAnalyzer.abc6ba2-edd5-4419-8646-a55d0a83f7ff/>
[repo]:<https://github.com/ErikEJ/SqlServer.Rules>

# T-SQL Analyzer

## Live Code Analysis for SQL scripts in Visual Studio

[![Build](https://github.com/ErikEJ/SqlServer.Rules/actions/workflows/vsix.yml/badge.svg)](https://github.com/ErikEJ/SqlServer.Rules/actions/workflows/vsix.yml)
![GitHub Sponsors](https://img.shields.io/github/sponsors/ErikEJ)

Download this extension from the [Visual Studio Marketplace][marketplace]
or get the [CI build][vsixgallery]

----------------------------------------

Analyze your SQL scripts as you type, and get suggestions for improvements based on best practices. The analyzer has over [140 rules](https://github.com/ErikEJ/SqlServer.Rules/blob/master/docs/readme.md) covering performance, security, maintainability, and more.

![editor](Images/editor.png)

The extension works with both SQL Server and Azure SQL Database projects based on [MSBuild.Sdk.SqlProj](https://github.com/rr-wfm/MSBuild.Sdk.SqlProj) or [Microsoft.Build.Sql](https://github.com/microsoft/DacFx/tree/main/src/Microsoft.Build.Sql) as well as classic [SQL database projects](https://learn.microsoft.com/sql/tools/sql-database-projects/get-started?view=sql-server-ver17&pivots=sq1-visual-studio).

The extension will respect any rule configuration you have in your SQL project, including whether analysis is enabled, SQL version and rule suppression.

```xml
<Project Sdk="MSBuild.Sdk.SqlProj/4.2.0">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <SqlServerVersion>Sql170</SqlServerVersion>
    <RunSqlCodeAnalysis>True</RunSqlCodeAnalysis>
    <CodeAnalysisRules>-SqlServer.Rules.SRD0006</CodeAnalysisRules>
    <!-- This property can be added to your .sqlproj file to support wildcard rule filters, -->
    <!-- will override'CodeAnalysisRules' above if present -->
    <AnalyzerCodeAnalysisRules>-SqlServer.Rules.SRD0006;-Microsoft.*</AnalyzerCodeAnalysisRules>
  </PropertyGroup>
</Project>
```

In addition, the extension supports analysis of any SQL script in your editor, whether it is part of a project or not. You can customize the behavior of the extension via Tools/Options.

### Customizing Rules

All rules are enabled by default. You can fine-tune them in Tools/Options using a simple expression:

| Promote a rule to an error | `+!SqlServer.Rules.SRN0001` |
| Combine several | `-SqlServer.Rules.SRD0004;+!SqlServer.Rules.SRN0001` |
| Disable a single rule | `-SqlServer.Rules.SRD0004` |
| Disable all naming rules | `-SqlServer.Rules.SRN*` |
| Promote a rule to an error | `+!SqlServer.Rules.SRN0005` |
| Combine several | `-SqlServer.Rules.SRD0004;+!SqlServer.Rules.SRN0005` |

You can set this expression in the `Rules expression` option under Tools/Options when a SQL project rule configuration is not available.

The extension also adds a menu item under `Tools` to run the T-SQL Analyzer against the currently open SQL script in the editor.

![toolsmenu](Images/toolsmenu.png)

### EditorConfig

Set **EditorConfig path** in Tools/Options to the full path of an EditorConfig file to use it explicitly for analysis, including scripts in SQL projects. Leave the setting empty to use normal EditorConfig discovery.

Use per-rule severity settings for SqlServer.Rules in the matching section:

```ini
[*.sql]
sqlserver_rules.srd0006.severity = none
sqlserver_rules.srn0007.severity = error
```

Supported values are `none`, `warning` and `error`. Project rule settings take precedence for project scripts; explicit rule overrides take precedence over EditorConfig. Native SQL Project builds do not consume these severity settings for either Microsoft or SqlServer.Rules rules. Configure native project rule settings as needed, or run the CLI with `--editorconfig` in CI to enforce the SqlServer.Rules severity policy. Configuration errors are reported in the Output window; previous findings remain until analysis succeeds.

### Analysis Errors

If a script cannot be fully modeled or an analysis rule fails, the available findings are still shown in the Error List. Details of these errors (kind, code, and message) are written to the **T-SQL Analyzer** pane in **View > Output**. Findings may be incomplete until these errors are resolved.

### Installation Requirements

- The extension automatically uses the .NET 10 `dnx` command to run the T-SQL Analyzer CLI tool as a NuGet package. No separate installation is required.
- The [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download) is required and is automatically installed with the multiple workloads in Visual Studio.

## How can I help?

If you enjoy using the extension, please give it a ★★★★★ rating on the [Visual Studio Marketplace][marketplace].

Should you encounter bugs or have feature requests, head over to the [GitHub repo][repo] to open an issue if one doesn't already exist.

Another way to help out is to [sponsor me on GitHub](https://github.com/sponsors/ErikEJ).

If you would like to contribute code, please fork the [GitHub repo][repo] and submit a pull request.
