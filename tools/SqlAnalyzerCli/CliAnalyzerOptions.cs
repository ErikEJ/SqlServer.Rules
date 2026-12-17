using CommandLine;
using Microsoft.SqlServer.Dac.Model;

namespace ErikEJ.SqlAnalyzer;

internal sealed class CliAnalyzerOptions
{
    [Value(0, MetaName = "output", HelpText = "Output file name", Required = false)]

    [Option(
        'i',
        "input",
        HelpText = ".sql script file(s) to analyze - if not supplied, assumes all .sql files under current directory.",
        Required = false)]
    public IList<string>? Scripts { get; set; } = [];

    [Option(
        'c',
        "connectionstring",
        HelpText = "Connection string of the database to analyze",
        Required = false)]
    public string? ConnectionString { get; set; }

    [Option(
        'r',
        longName: "rules",
        Required = false,
        HelpText = "Rules to ignore: 'Rules:-SqlServer.Rules.SRN0007;-SqlServer.Rules.SRD*'")]
    public string Rules { get; set; } = string.Empty;

    [Option(
        's',
        longName: "sqlversion",
        Required = false,
        HelpText = "SQL Server release version, like 'Sql160' or 'SqlAzure' - defaults to 'Sql160'")]
    public SqlServerVersion SqlVersion { get; set; } = SqlServerVersion.Sql160;

    [Option(
        'n',
        longName: "nologo",
        Required = false,
        HelpText = "Compact output without logo and informational messages")]
    public bool NoLogo { get; set; }

    [Option(
        'e',
        longName: "ignore-model-error",
        Required = false,
        HelpText = "Comma-separated model error codes that do not affect the exit code, e.g. SQL70590,SQL46010")]
    public string? IgnoredModelErrors { get; set; }

    [Option(
        'f',
        longName: "format",
        Required = false,
        HelpText = "PREVIEW: Attempt to format the .sql files selected for analysis.")]
    public bool Format { get; set; }

    [Option(
        'o',
        longName: "output",
        Required = false,
        HelpText = "Optional file name of output file in .xml, .json or .sarif format")]
    public string? OutputFile { get; set; }

    [Option(
        "baseline",
        HelpText = "Baseline file of accepted problems - only problems that it does not cover are reported.",
        Required = false)]
    public string? BaselinePath { get; set; }

    [Option(
        "update-baseline",
        HelpText = "Write the problems found to the --baseline file, creating or replacing it.",
        Required = false)]
    public bool UpdateBaseline { get; set; }

    [Option(
        'a',
        "analyzers",
        HelpText = "Directory path of additional analyzer .dll files, can be specified multiple times.",
        Required = false)]
    public IList<string>? AdditionalAnalyzers { get; set; } = [];

    [Option(
        't',
        "text",
        HelpText = "String to analyze",
        Required = false)]
    public string? Text { get; set; }

    [Option(
        "editorconfig",
        HelpText = "Apply the [*.sql] settings from an EditorConfig file to all analyzed objects.",
        Required = false)]
    public string? EditorConfigPath { get; set; }

    [Option(
        "server-mode",
        Required = false,
        Hidden = true,
        HelpText = "Run in long-lived server mode, accepting analysis requests via stdin/stdout")]
    public bool ServerMode { get; set; }
}
