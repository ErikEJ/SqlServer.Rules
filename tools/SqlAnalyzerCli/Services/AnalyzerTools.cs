using System.ComponentModel;
using ErikEJ.DacFX.TSQLAnalyzer.Protocol;
using ModelContextProtocol.Server;

namespace SqlAnalyzerCli.Services;

[McpServerToolType]
public sealed class AnalyzerTools
{
    [McpServerTool(UseStructuredContent = true)]
    [Description("Analyzes a T-SQL (SQL Server) script for design, naming, performance problems and bad practices, using the SqlServer.Rules static code-analysis ruleset. Use this to review or lint SQL such as stored procedures, functions, views, CREATE/ALTER statements and any ad-hoc T-SQL before deploying them. Optionally provide the SQL source path to discover its .editorconfig, an explicit editorConfigPath to apply one config across the analysis, and a rules expression for request-specific overrides. Returns a structured result with status, problems (rule, severity, location, message and documentation link), and nullable errors (kind, code and message). A success response with errors means analysis is incomplete; available problems are still returned. An error response contains an error message and must not be treated as a clean script.")]
    public static Task<ServerResponse> FindSqlScriptProblems(
        [Description("The complete T-SQL script to analyze, for example one or more CREATE/ALTER statements for stored procedures, functions, views, or tables. Provide the full script text, not a file path.")] string sqlScript,
        [Description("Optional path of the SQL source file. Used to discover its .editorconfig policy.")] string? sourcePath = null,
        [Description("Optional explicit .editorconfig file to apply to the analysis.")] string? editorConfigPath = null,
        [Description("Optional rule expression override, for example Rules:-SqlServer.Rules.SRD0004;+!SqlServer.Rules.SRN0005.")] string? rules = null)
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
            Path = sourcePath,
            EditorConfigPath = editorConfigPath,
            Rules = rules,
        }));
    }
}
