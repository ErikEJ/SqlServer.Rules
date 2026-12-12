namespace SqlAnalyzerCli.Services;

public sealed class RuleExplanation
{
    public string Status { get; set; } = string.Empty;

    public string? Rule { get; set; }

    public string? Name { get; set; }

    public string? Description { get; set; }

    public string? HelpLink { get; set; }

    public string? Error { get; set; }
}
