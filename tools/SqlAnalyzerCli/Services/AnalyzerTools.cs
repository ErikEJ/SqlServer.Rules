using System.ComponentModel;
using ErikEJ.DacFX.TSQLAnalyzer.Extensions;
using ErikEJ.DacFX.TSQLAnalyzer.Protocol;
using Microsoft.SqlServer.Dac.CodeAnalysis;
using Microsoft.SqlServer.Dac.Model;
using ModelContextProtocol.Server;

namespace SqlAnalyzerCli.Services;

[McpServerToolType]
public sealed class AnalyzerTools
{
    [McpServerTool(UseStructuredContent = true)]
    [Description("Analyzes a T-SQL (SQL Server) script for design, naming, performance problems and bad practices, using the SqlServer.Rules static code-analysis ruleset. Use this to review or lint SQL such as stored procedures, functions, views, CREATE/ALTER statements and any ad-hoc T-SQL before deploying them. Returns a structured result with status, problems (rule, severity, location, message and documentation link), and nullable errors (kind, code and message). A success response with errors means analysis is incomplete; available problems are still returned. An error response contains an error message and must not be treated as a clean script.")]
    public static Task<ServerResponse> FindSqlScriptProblems(
        [Description("The complete T-SQL script to analyze, for example one or more CREATE/ALTER statements for stored procedures, functions, views, or tables. Provide the full script text, not a file path.")] string sqlScript)
    {
        if (string.IsNullOrWhiteSpace(sqlScript))
        {
            return Task.FromResult(new ServerResponse
            {
                Status = "error",
                Error = "No script specified, make sure to select one.",
            });
        }

        return Task.FromResult(ServerMode.BuildAnalyzeResponse(new ServerRequest
        {
            Command = "analyze",
            Content = sqlScript,
        }));
    }

    [McpServerTool(UseStructuredContent = true)]
    [Description("Analyzes a SQL file, a folder recursively containing SQL files, or a DACPAC on the server's local filesystem. Returns findings with source locations and any errors; errors mean analysis may be incomplete. Does not modify files.")]
    public static Task<ServerResponse> FindSqlPathProblems(
        [Description("Path to an existing .sql file, directory, or .dacpac file on the server's local filesystem.")] string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult(new ServerResponse { Status = "error", Error = "A path is required." });
        }

        if (File.Exists(path)
            && !Path.GetExtension(path).Equals(".sql", StringComparison.OrdinalIgnoreCase)
            && !Path.GetExtension(path).Equals(".dacpac", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new ServerResponse { Status = "error", Error = "The file must be a .sql or .dacpac file." });
        }

        return Task.FromResult(ServerMode.BuildAnalyzeResponse(new ServerRequest { Command = "analyze", Path = path }));
    }

    [McpServerTool(UseStructuredContent = true)]
    [Description("Explains an installed SQL analysis rule by its full or short rule ID, returning its name, description and documentation link when available.")]
    public static RuleExplanation ExplainSqlRule(
        [Description("Rule ID from a finding, such as SqlServer.Rules.SRD0006 or SRD0006.")] string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId))
        {
            return new RuleExplanation { Status = "error", Error = "A rule ID is required." };
        }

        var id = ruleId.Trim();
        var rules = new CodeAnalysisServiceFactory().CreateAnalysisService(SqlServerVersion.Sql160).GetRules();
        var rule = rules.FirstOrDefault(r => string.Equals(r.RuleId, id, StringComparison.OrdinalIgnoreCase))
            ?? rules.FirstOrDefault(r => string.Equals(r.RuleId.Split('.').Last(), id, StringComparison.OrdinalIgnoreCase));
        if (rule == null)
        {
            return new RuleExplanation { Status = "error", Error = $"Unknown rule: {id}" };
        }

        var shortId = rule.RuleId.Split('.').Last();
        var helpLink = SqlRuleProblemExtensions.GetMicrosoftRuleHelpLink(rule.RuleId);
        if (rule.RuleId.StartsWith("SqlServer.Rules.", StringComparison.Ordinal))
        {
            var category = shortId[2] switch { 'N' => "Naming", 'P' => "Performance", _ => "Design" };
            helpLink = $"https://github.com/ErikEJ/SqlServer.Rules/blob/master/docs/{category}/{shortId}.md";
        }

        return new RuleExplanation
        {
            Status = "success",
            Rule = rule.RuleId,
            Name = rule.DisplayName,
            Description = rule.DisplayDescription,
            HelpLink = helpLink,
        };
    }
}
