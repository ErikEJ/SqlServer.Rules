# Proposal: Shared EditorConfig policy for SQL analysis

Status: design proposal, not implemented. See [issue #851](https://github.com/ErikEJ/SqlServer.Rules/issues/851).

## Goal

Let a team check in one policy for rule enablement and severity, used by the live analyzers, CLI, MCP server and SQL Project analysis. Preserve existing behavior when no policy is configured. The policy primarily targets the much larger SqlServer.Rules rule set; Microsoft rules require special handling in SQL Project builds.

```ini
root = true

[*.sql]
sqlserver_rules.profile = recommended
sqlserver_rules.srd0003.severity = none
sqlserver_rules.srn0007.severity = error
```

## Policy

- Support `none`, `warning` and `error` for each SqlServer.Rules rule. `none` suppresses findings; the implementation may skip execution when it can prove the rule is disabled for the entire analysis.
- Offer versioned `recommended`, `strict` and `azure-sql` profiles. Define their exact rule selections and severity values before shipping; pin a profile version so an upgrade does not silently change a checked-in policy. Azure SQL is a policy choice, not a substitute for selecting the SQL target version.
- Resolve normal EditorConfig settings per source file, respecting section matching, inheritance and `unset`. Preserve the existing SRN0007 and SRD0097 settings and the origin of relative policy paths.
- An explicitly selected EditorConfig file remains an analysis-wide override, with the current behavior of reading its `[*.sql]` sections. DACPACs, databases, ZIPs and text inputs can use this mode when source paths are unavailable.
- Diagnose malformed values and unknown profiles rather than silently accepting them. Make the effective policy and its source inspectable.

## Precedence

Resolve each rule independently, from highest to lowest priority:

1. Explicit CLI or server-request rule overrides.
2. Explicit SQL Project rule settings, when analyzing a project.
3. Per-rule EditorConfig settings.
4. The selected profile.
5. Existing rule defaults.

For standalone editor files, editor rule settings take the project-settings place. For project files, continue to prefer project configuration over editor rule settings, as the live extensions already document. An override affects only the rules it addresses; an empty or absent setting is not an override. Keep the existing meaning of rule expressions, including wildcard filters and `+!` promotion, and document conflicts and their winning source. Turning analysis off remains separate from disabling a rule.

An explicit EditorConfig path selects the EditorConfig source; it does not outrank explicit rule overrides or SQL Project rule settings. Existing users without a policy must retain their current results and precedence.

## SQL Projects and Microsoft rules

Microsoft's DacFx rules **do not read this EditorConfig policy during native SQL Project builds in CI**. Installing a live analyzer does not change that. Continue configuring Microsoft rules with the project's native rule settings unless a build integration explicitly translates the shared policy. Do not imply that the approximately 15 Microsoft rules and the much larger SqlServer.Rules set have identical native support.

Investigate an opt-in build integration that resolves the policy and translates representable settings into the native rule configuration before DacFx analysis. Apply explicit project settings on top. Verify the supported properties and severity mapping separately for Microsoft.Build.Sql, MSBuild.Sdk.SqlProj and classic SSDT; do not assume the same integration works in all three.

Native rule settings may be model-wide, while EditorConfig can vary by file. If the build cannot represent a requested policy, report the limitation instead of silently claiming equivalent enforcement. As an alternative, run the CLI with the shared policy as a separate CI analysis step; avoid also reporting the same rules through native analysis without a deliberate deduplication strategy.

For project files open in a live analyzer, use the same project overrides and policy as the build. Investigate how to identify duplicate live and build diagnostics without hiding distinct findings. Until build integration is proven, explain any difference between live results and native CI results.

## Tool integration

- **Live analyzers:** discover per-file policy, honor project configuration where available, and surface configuration errors and the effective setting. Reanalyze when relevant policy files change.
- **CLI and server mode:** resolve policy in the shared analyzer rather than independently in output renderers. Apply effective severity consistently to console output, serialized reports, server responses and exit status.
- **MCP:** accept an optional source path or explicit policy path in addition to script text. Without either, do not pretend to discover a repository policy; use existing defaults and request overrides.

## Validation and open questions

Before implementation, verify DacFx can express each desired severity and whether source-level policy can be applied safely to model-scoped rules and findings without reliable source paths. Define how unsupported combinations are reported; do not silently weaken CI enforcement.

Test nested and explicit EditorConfig files, `unset`, profiles and version pinning, per-rule overrides, wildcard expressions, and configuration errors. Cover project versus standalone live analysis, CLI and MCP requests, source-less inputs, all output formats and exit status. Test native builds for both custom and Microsoft rules, including conflicting project settings and file-specific policies, across supported SQL Project hosts.
