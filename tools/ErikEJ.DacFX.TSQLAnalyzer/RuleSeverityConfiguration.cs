using System.Runtime.InteropServices;
using EditorConfig.Core;
using Microsoft.SqlServer.Dac.CodeAnalysis;

namespace ErikEJ.DacFX.TSQLAnalyzer;

internal enum RuleSeveritySetting
{
    None,
    Warning,
    Error,
}

internal sealed class RuleSeverityConfiguration
{
    private const string PropertyPrefix = "sqlserver_rules.";
    private const string SeveritySuffix = ".severity";
    private const string RuleIdPrefix = "SqlServer.Rules.";
    private static readonly EditorConfigParser SourceConfigParser = new(EditorConfigFileCache.GetOrCreate);
    private static readonly StringComparer PathComparer = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly Dictionary<string, RuleSeveritySetting> explicitSettings;
    private readonly Dictionary<string, IReadOnlyDictionary<string, RuleSeveritySetting>> sourceSettings = new(PathComparer);
    private readonly HashSet<string> explicitErrorRules;
    private readonly HashSet<string> explicitErrorRuleSets;
    private readonly HashSet<string> knownRules;

    private RuleSeverityConfiguration(
        Dictionary<string, RuleSeveritySetting> explicitSettings,
        HashSet<string> explicitErrorRules,
        HashSet<string> explicitErrorRuleSets,
        HashSet<string> knownRules)
    {
        this.explicitSettings = explicitSettings;
        this.explicitErrorRules = explicitErrorRules;
        this.explicitErrorRuleSets = explicitErrorRuleSets;
        this.knownRules = knownRules;
    }

    public static RuleSeverityConfiguration Load(
        string? explicitEditorConfigPath,
        IEnumerable<string> sourceFiles,
        IEnumerable<string> rules,
        string? rulesExpression)
    {
        var knownRules = new HashSet<string>(rules, StringComparer.OrdinalIgnoreCase);
        var (errorRules, errorRuleSets) = ParseExplicitErrorRules(rulesExpression);
        var explicitSettings = string.IsNullOrWhiteSpace(explicitEditorConfigPath)
            ? new Dictionary<string, RuleSeveritySetting>(StringComparer.OrdinalIgnoreCase)
            : LoadExplicitSettings(explicitEditorConfigPath, knownRules);
        var configuration = new RuleSeverityConfiguration(explicitSettings, errorRules, errorRuleSets, knownRules);

        if (string.IsNullOrWhiteSpace(explicitEditorConfigPath))
        {
            foreach (var sourceFile in sourceFiles.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                configuration.LoadSourceSettings(sourceFile);
            }
        }

        return configuration;
    }

    public bool Suppresses(string ruleId, string? sourcePath)
    {
        if (!IsCustomRule(ruleId) || HasExplicitErrorOverride(ruleId))
        {
            return false;
        }

        return TryGetSetting(ruleId, sourcePath, out var setting) && setting == RuleSeveritySetting.None;
    }

    public void Apply(IEnumerable<SqlRuleProblem> problems)
    {
        foreach (var problem in problems)
        {
            if (string.IsNullOrWhiteSpace(problem.RuleId))
            {
                continue;
            }

            if (HasExplicitErrorOverride(problem.RuleId))
            {
                problem.Severity = SqlRuleProblemSeverity.Error;
                continue;
            }

            if (!IsCustomRule(problem.RuleId)
                || !TryGetSetting(problem.RuleId, problem.SourceName, out var setting))
            {
                continue;
            }

            problem.Severity = setting switch
            {
                RuleSeveritySetting.Warning => SqlRuleProblemSeverity.Warning,
                RuleSeveritySetting.Error => SqlRuleProblemSeverity.Error,
                _ => problem.Severity,
            };
        }
    }

    private static Dictionary<string, RuleSeveritySetting> LoadExplicitSettings(string path, HashSet<string> knownRules)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = EditorConfigFile.Parse(new StringReader(File.ReadAllText(Path.GetFullPath(path))));
        foreach (var section in file.Sections.Where(section => string.Equals(section.Glob, "*.sql", StringComparison.Ordinal)))
        {
            foreach (var property in section)
            {
                if (string.Equals(property.Value, "unset", StringComparison.OrdinalIgnoreCase))
                {
                    properties.Remove(property.Key);
                }
                else
                {
                    properties[property.Key] = property.Value;
                }
            }
        }

        return ParseSettings(properties, path, knownRules);
    }

    private void LoadSourceSettings(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || sourcePath == "-1")
        {
            return;
        }

        string fullPath;
        try
        {
            if (!Path.GetExtension(sourcePath).Equals(".sql", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            fullPath = Path.GetFullPath(sourcePath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return;
        }

        if (sourceSettings.ContainsKey(fullPath))
        {
            return;
        }

        var properties = SourceConfigParser.Parse(fullPath).Properties;
        sourceSettings[fullPath] = ParseSettings(properties, fullPath, knownRules);
    }

    private bool TryGetSetting(string ruleId, string? sourcePath, out RuleSeveritySetting setting)
    {
        if (explicitSettings.TryGetValue(ruleId, out setting))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(sourcePath) || sourcePath == "-1")
        {
            setting = default;
            return false;
        }

        string fullPath;
        try
        {
            if (!Path.GetExtension(sourcePath).Equals(".sql", StringComparison.OrdinalIgnoreCase))
            {
                setting = default;
                return false;
            }

            fullPath = Path.GetFullPath(sourcePath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            setting = default;
            return false;
        }

        if (!sourceSettings.TryGetValue(fullPath, out var settings))
        {
            LoadSourceSettings(fullPath);
            sourceSettings.TryGetValue(fullPath, out settings);
        }

        return settings is not null && settings.TryGetValue(ruleId, out setting);
    }

    private static Dictionary<string, RuleSeveritySetting> ParseSettings(
        IReadOnlyDictionary<string, string> properties,
        string source,
        HashSet<string> knownRules)
    {
        var settings = new Dictionary<string, RuleSeveritySetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in properties)
        {
            if (!key.StartsWith(PropertyPrefix, StringComparison.OrdinalIgnoreCase)
                || !key.EndsWith(SeveritySuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var shortRuleId = key[PropertyPrefix.Length..^SeveritySuffix.Length].ToUpperInvariant();
            if (!shortRuleId.StartsWith("SR", StringComparison.Ordinal)
                || shortRuleId.Length < 3
                || !shortRuleId.Skip(2).All(char.IsLetterOrDigit))
            {
                throw new ArgumentException($"Invalid SqlServer.Rules severity key '{key}' in '{source}'.");
            }

            var ruleId = RuleIdPrefix + shortRuleId;
            if (!knownRules.Contains(ruleId))
            {
                throw new ArgumentException($"Unknown SqlServer.Rules rule '{ruleId}' in '{source}'.");
            }

            var severity = value.Trim().ToLowerInvariant() switch
            {
                "none" => RuleSeveritySetting.None,
                "warning" => RuleSeveritySetting.Warning,
                "error" => RuleSeveritySetting.Error,
                "unset" => (RuleSeveritySetting?)null,
                _ => throw new ArgumentException($"Invalid severity '{value}' for '{key}' in '{source}'; expected none, warning or error."),
            };

            if (severity.HasValue)
            {
                settings[ruleId] = severity.Value;
            }
        }

        return settings;
    }

    private static bool IsCustomRule(string ruleId)
        => ruleId.StartsWith(RuleIdPrefix, StringComparison.OrdinalIgnoreCase);

    private bool HasExplicitErrorOverride(string ruleId)
        => explicitErrorRules.Contains(ruleId)
            || explicitErrorRuleSets.Any(ruleSet => ruleId.StartsWith(ruleSet, StringComparison.OrdinalIgnoreCase));

    private static (HashSet<string> Rules, HashSet<string> RuleSets) ParseExplicitErrorRules(string? rulesExpression)
    {
        var rules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ruleSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rulesExpression))
        {
            return (rules, ruleSets);
        }

        var expression = rulesExpression.Trim();
        if (expression.StartsWith("Rules:", StringComparison.OrdinalIgnoreCase))
        {
            expression = expression["Rules:".Length..];
        }

        foreach (var entry in expression.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(entry => entry.StartsWith("+!", StringComparison.Ordinal) && entry.Length > 2))
        {
            var ruleId = entry[2..];
            if (ruleId.EndsWith('*'))
            {
                ruleSets.Add(ruleId[..^1]);
            }
            else
            {
                rules.Add(ruleId);
            }
        }

        return (rules, ruleSets);
    }
}
