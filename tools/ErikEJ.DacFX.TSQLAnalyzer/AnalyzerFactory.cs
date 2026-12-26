using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ErikEJ.DacFX.TSQLAnalyzer.Extensions;
using ErikEJ.DacFX.TSQLAnalyzer.Services;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.CodeAnalysis;
using Microsoft.SqlServer.Dac.Model;
using SqlServer.Rules;

namespace ErikEJ.DacFX.TSQLAnalyzer;

public class AnalyzerFactory
{
    private readonly SqlFileCollector sqlFileCollector = new();
    private readonly HashSet<string> ignoredRules = new();
    private readonly HashSet<string> ignoredRuleSets = new();
    private readonly AnalyzerOptions request;
    private Dictionary<string, string> files = [];
    private Dictionary<string, string> filesWithModelErrors = [];

    public AnalyzerFactory(AnalyzerOptions analyzerOptions)
    {
        request = analyzerOptions;
    }

    public AnalyzerResult Analyze()
    {
        var result = new AnalyzerResult();

        if ((request.Scripts == null || request.Scripts.Count == 0) && request.ConnectionString == null && string.IsNullOrEmpty(request.Script))
        {
            throw new ArgumentException("No script paths, script body or connection string specified");
        }

        if (!string.IsNullOrWhiteSpace(request.Rules))
        {
            BuildRuleLists(request.Rules);
        }

        var baseline = LoadBaseline();

        using var model = GenerateTSqlModel(result);

        if (model == null)
        {
            throw new ArgumentException("Model creation failed");
        }

        var (analysisResult, rules) = AnalyzeModel(model);
        var problems = analysisResult.Problems.ToList();
        var analysisErrors = analysisResult.GetAllErrors().ToList();

        result.Result = analysisResult;
        result.AnalysisSucceeded = analysisResult.AnalysisSucceeded;

        foreach (var (fileName, contents) in filesWithModelErrors)
        {
            var fileResult = AnalyzeFileWithModelErrors(fileName, contents);

            // Problems without this source name are about the database, and are already reported for the shared model.
            problems.AddRange(fileResult.Problems.Where(p => p.SourceName == fileName));

            // Initialization errors are the same for every model.
            analysisErrors.AddRange(fileResult.AnalysisErrors);
            analysisErrors.AddRange(fileResult.SuppressionErrors);
            result.AnalysisSucceeded &= fileResult.AnalysisSucceeded;
        }

        result.Problems = problems;
        result.AnalysisErrors = analysisErrors;

        if (baseline != null)
        {
            result.Problems = baseline.GetNewProblems(problems);
            result.BaselinedProblemCount = problems.Count - result.Problems.Count;
        }

        if (result.AnalysisSucceeded)
        {
            if (request.UpdateBaseline)
            {
                Baseline.Save(request.BaselinePath!, problems);
                result.Problems = [];
                result.BaselinedProblemCount = problems.Count;
            }

            if (request.OutputFile != null)
            {
                SaveOutputFile(result, rules);
            }

            if (request.Format)
            {
                Format(files, result);
            }
        }

        return result;
    }

    /// <summary>
    /// Validates an explicit EditorConfig even when no SQL is available for analysis.
    /// </summary>
    /// <param name="path">The EditorConfig path.</param>
    public static void ValidateEditorConfig(string path)
    {
        var service = new CodeAnalysisServiceFactory().CreateAnalysisService(SqlServerVersion.Sql160);
        ConfigureEditorConfig(service, path);
    }

    private (CodeAnalysisResult Result, IEnumerable<RuleDescriptor> Rules) AnalyzeModel(TSqlModel model)
    {
        var settings = new CodeAnalysisServiceSettings();

        if (request.AdditionalAnalyzers?.Count > 0)
        {
            settings.AssemblyLookupPath = string.Join(';', request.AdditionalAnalyzers.Distinct());
        }

        var factory = new CodeAnalysisServiceFactory();
        var service = factory.CreateAnalysisService(model, settings);

        ConfigureEditorConfig(service, request.EditorConfigPath);
        DisableIgnoredRules(service);

        service.SetProblemSuppressor(IsSuppressed);

        var analysisResult = service.Analyze(model)
            ?? throw new ArgumentException("Analysis failed");

        return (analysisResult, service.GetRules());
    }

    // DacFx keeps the objects of a file that fails with a model error, but does not accept any more files in that model.
    // Each of these files is therefore analyzed in a model of its own.
    private CodeAnalysisResult AnalyzeFileWithModelErrors(string fileName, string contents)
    {
        using var model = CreateModel();

        try
        {
            model.AddOrUpdateObjects(contents, fileName, new TSqlObjectOptions());
        }
        catch (DacModelException)
        {
            // Already in ModelErrors: the file failed in the shared model.
        }

        return AnalyzeModel(model).Result;
    }

    private static void ConfigureEditorConfig(CodeAnalysisService service, string? editorConfigPath)
    {
        if (string.IsNullOrWhiteSpace(editorConfigPath))
        {
            return;
        }

        var path = Path.GetFullPath(editorConfigPath);
        RuleEditorConfig configuration;
        try
        {
            configuration = RuleEditorConfig.Load(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new ArgumentException($"Unable to load EditorConfig file '{path}': {exception.Message}", exception);
        }

        var rules = service.GetRules().Select(descriptor => descriptor.Rule).OfType<BaseSqlCodeAnalysisRule>().ToList();
        if (rules.Count == 0)
        {
            throw new ArgumentException("SqlServer.Rules is unavailable; the EditorConfig override cannot be applied.");
        }

        foreach (var rule in rules)
        {
            rule.EditorConfig = configuration;
        }
    }

    private Baseline? LoadBaseline()
    {
        if (string.IsNullOrWhiteSpace(request.BaselinePath))
        {
            if (request.UpdateBaseline)
            {
                throw new ArgumentException("A baseline file must be specified to update the baseline");
            }

            return null;
        }

        // The XML report is written from all problems found and is not filtered.
        if (request.OutputFile?.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw new ArgumentException("A baseline cannot be combined with an output file of type 'xml'; use type 'json' or type 'sarif'");
        }

        return request.UpdateBaseline ? null : Baseline.Load(request.BaselinePath);
    }

    private void SaveOutputFile(AnalyzerResult result, IEnumerable<RuleDescriptor> rules)
    {
        var outputFile = GetOutputFile(request.OutputFile);

        if (outputFile != null)
        {
            if (outputFile.Exists)
            {
                outputFile.Delete();
            }

            var modelErrors = result.ModelErrors;

            if (modelErrors.Count > 0)
            {
                var errorsFilePath = Path.ChangeExtension(outputFile.FullName, ".errors.txt");

                File.WriteAllText(errorsFilePath, string.Join(Environment.NewLine, modelErrors.Select(e => e.Value.Format(e.Key))), Encoding.UTF8);
            }

            if (outputFile.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                SaveXml(result, outputFile.FullName);

                result.OutputFile = outputFile.FullName;
            }

            if (outputFile.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                var problemList = new ProblemList { Problems = new List<PlainProblem>() };

                foreach (var problem in result.Problems)
                {
                    problemList.Problems.Add(new PlainProblem
                    {
                        Column = result.GetAdjustedColumn(problem.StartLine, problem.StartColumn, problem.SourceName),
                        Line = problem.StartLine,
                        Description = problem.Description,
                        Rule = problem.RuleId,
                        Severity = problem.Severity.ToString(),
                        SourceFile = problem.SourceName,
                    });
                }

                File.WriteAllText(outputFile.FullName, JsonSerializer.Serialize(problemList), Encoding.UTF8);
            }

            if (outputFile.Extension.Equals(".sarif", StringComparison.OrdinalIgnoreCase))
            {
                SarifWriter.Write(outputFile.FullName, result, rules, request.Rules, Directory.GetCurrentDirectory());

                result.OutputFile = outputFile.FullName;
            }
        }
    }

    private static void SaveXml(AnalyzerResult result, string path)
    {
        result.Result!.SerializeResultsToXml(path);

        var otherProblems = result.Problems.Skip(result.Result.Problems.Count).ToList();
        if (otherProblems.Count == 0)
        {
            return;
        }

        // DacFx only serializes its own result, so problems from files with model errors are added in the same format.
        var document = XDocument.Load(path);
        foreach (var problem in otherProblems)
        {
            document.Root!.Add(new XElement(
                "Problem",
                new XElement("Rule", problem.RuleId),
                new XElement("ProblemDescription", problem.Description),
                new XElement("SourceFile", problem.SourceName),
                new XElement("Line", problem.StartLine),
                new XElement("Column", result.GetAdjustedColumn(problem.StartLine, problem.StartColumn, problem.SourceName)),
                new XElement("Severity", problem.Severity)));
        }

        document.Save(path);
    }

    private void Format(Dictionary<string, string> files, AnalyzerResult result)
    {
        var formatter = new Formatter();

        var formattedFiles = new List<string>();

        foreach (var file in files)
        {
            var formatted = Formatter.Format(file.Value, file.Key);

            if (formatted.Completed)
            {
                File.WriteAllText(file.Key, formatted.FormattedText, Encoding.UTF8);
                result.FormattedFiles.Add(file.Key);
            }
        }
    }

    private TSqlModel GenerateTSqlModel(AnalyzerResult result)
    {
        var model = CreateModel();

        if (request.Scripts != null && request.Scripts.Count > 0 && request.ConnectionString == null)
        {
            var files = sqlFileCollector.ProcessList(request.Scripts);

            if (files.Count == 1 && files.First().Key.EndsWith(".dacpac", StringComparison.OrdinalIgnoreCase))
            {
                model = CreateDacpacModel(files.First().Key);
            }
            else if (files.Count == 1 && files.First().Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // The archive is extracted to a new temporary directory on every run, so its files have no stable
                // path to match a baseline on.
                if (!string.IsNullOrWhiteSpace(request.BaselinePath))
                {
                    throw new ArgumentException("A baseline cannot be used with .zip input");
                }

                var zipFile = files.First().Key;
                var targetDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
                ZipFile.ExtractToDirectory(zipFile, targetDirectory);

                files = sqlFileCollector.ProcessList([targetDirectory]);

                model = AddFilesToModel(result, model, files);
            }
            else
            {
                this.files = files;
                model = AddFilesToModel(result, model, files);
            }
        }
        else if (request.ConnectionString != null)
        {
            var dacpacExtractor = new DacpacExtractor(request.ConnectionString);
            var dbDacpac = dacpacExtractor.ExtractDacpac();

            model = CreateDacpacModel(dbDacpac.FullName);
        }
        else if (!string.IsNullOrWhiteSpace(request.Script))
        {
            AddScriptToModel(result, model, request.Script, request.ScriptPath);
        }

        return model;
    }

    private TSqlModel CreateModel()
        => new(
            request.SqlVersion,
            new TSqlModelOptions
            {
                PageVerifyMode = PageVerifyMode.Checksum,
                QueryStoreCaptureMode = QueryStoreCaptureMode.Auto,
                QueryStoreDesiredState = QueryStoreDesiredState.ReadWrite,
                TargetRecoveryTimePeriod = 60,
            });

    private TSqlModel AddFilesToModel(AnalyzerResult result, TSqlModel model, Dictionary<string, string> files)
    {
        if (files.Count == 0)
        {
            throw new ArgumentException("No files found to analyze");
        }

        result.FileCount = files.Count;

        var failedFiles = new Dictionary<string, string>();

        while (true)
        {
            var rebuild = false;

            foreach (var (fileName, fileContents) in files)
            {
                if (failedFiles.ContainsKey(fileName))
                {
                    continue;
                }

                var (contents, adjustments) = BatchWrapper.WrapWithAdjustments(fileContents);
                if (adjustments.Count > 0)
                {
                    result.ColumnAdjustmentsByFile[fileName] = adjustments;
                }

                try
                {
                    model.AddOrUpdateObjects(contents, fileName, new TSqlObjectOptions());
                }
                catch (DacModelException dex)
                {
                    result.ModelErrors.Add(fileName, dex);
                    if (files.Count == 1)
                    {
                        continue;
                    }

                    failedFiles.Add(fileName, contents);
                    model.Dispose();
                    model = CreateModel();
                    rebuild = true;
                    break;
                }
            }

            if (!rebuild)
            {
                filesWithModelErrors = failedFiles;
                return model;
            }
        }
    }

    private static void AddScriptToModel(AnalyzerResult result, TSqlModel model, string script, string? sourcePath)
    {
        var (contents, adjustments) = BatchWrapper.WrapWithAdjustments(script);
        if (adjustments.Count > 0)
        {
            result.ColumnAdjustmentsByFile[sourcePath ?? string.Empty] = adjustments;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                model.AddObjects(contents, new TSqlObjectOptions());
            }
            else
            {
                model.AddOrUpdateObjects(contents, sourcePath, new TSqlObjectOptions());
            }
        }
        catch (DacModelException dex)
        {
            result.ModelErrors.Add(Guid.NewGuid().ToString(), dex);
        }
    }

    private static TSqlModel CreateDacpacModel(string dacpacPath)
        => TSqlModel.LoadFromDacpac(
                dacpacPath,
                new ModelLoadOptions
                {
                    LoadAsScriptBackedModel = true,
                    ModelStorageType = DacSchemaModelStorageType.Memory,
                });

    // Rules that only make sense for a real, named programmable object and are therefore pure
    // noise when raised against the synthetic procedure that wraps an ad-hoc batch.
    private static readonly HashSet<string> SyntheticObjectShapeRules = new(StringComparer.Ordinal)
    {
        "SqlServer.Rules.SRP0005", // SET NOCOUNT ON recommended in stored procedures and triggers
        "SqlServer.Rules.SRD0063", // IF-with-query rule is noise on synthetic wrappers for ad-hoc migration batches
    };

    private static bool IsNamingRule(string ruleId)
        => ruleId.Contains(".SRN", StringComparison.OrdinalIgnoreCase)
            || ruleId.EndsWith("SR0011", StringComparison.Ordinal)
            || ruleId.EndsWith("SR0012", StringComparison.Ordinal)
            || ruleId.EndsWith("SR0016", StringComparison.Ordinal);

    private static bool IsSyntheticAdhocElement(TSqlObject? element)
    {
        if (element == null)
        {
            return false;
        }

        try
        {
            return element.Name?.Parts?.Any(
                p => p.StartsWith(BatchWrapper.SyntheticObjectPrefix, StringComparison.Ordinal)) == true;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            // Some model elements do not expose a name; treat those as non-synthetic.
            return false;
        }
    }

    // Rules excluded with the rules filter are not executed at all: the analysis is faster, and an excluded rule that
    // fails on a script can no longer report an analysis error. The problem suppressor still covers the synthetic
    // ad hoc wrappers.
    private void DisableIgnoredRules(CodeAnalysisService service)
    {
        if (ignoredRules.Count == 0 && ignoredRuleSets.Count == 0)
        {
            return;
        }

        var disabled = service.GetRules()
            .Select(rule => rule.RuleId)
            .Where(ruleId => ignoredRules.Contains(ruleId)
                || ignoredRuleSets.Any(s => ruleId.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (disabled.Count == 0)
        {
            return;
        }

        // Same "-RuleId;-RuleId" syntax as SQL projects. CodeAnalysisRuleSettings.DisableRule only changes rules that
        // are already in the settings, so the settings are created from the string.
        var ruleSettings = CodeAnalysisRuleSettings.CreateFromSettingsString(
            string.Join(';', disabled.Select(ruleId => "-" + ruleId)), out _);
        service.ApplyRuleSettings(ruleSettings);
    }

    private bool IsSuppressed(SqlRuleProblemSuppressionContext context)
    {
        var ruleId = context.Rule.RuleId;

        if (ignoredRules.Contains(ruleId))
        {
            return true;
        }

        if (ignoredRuleSets.Any(s => ruleId.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Naming and procedure-shape rules raised against the generated wrapper procedure relate to
        // the synthetic object, not the user's ad-hoc script, so they are dropped as noise.
        if ((IsNamingRule(ruleId) || SyntheticObjectShapeRules.Contains(ruleId))
            && IsSyntheticAdhocElement(context.ModelElement))
        {
            return true;
        }

        return false;
    }

    private void BuildRuleLists(string rulesExpression)
    {
        char[] separator = [';'];
        rulesExpression = rulesExpression.Remove(0, 6);

        if (!string.IsNullOrWhiteSpace(rulesExpression))
        {
            foreach (var rule in rulesExpression.Split(
                separator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(rule => rule
                        .StartsWith('-')
                            && rule.Length > 1))
            {
                if (rule.Length > 2 && rule.EndsWith('*'))
                {
                    ignoredRuleSets.Add(rule[1..^1]);
                }
                else
                {
                    ignoredRules.Add(rule[1..]);
                }
            }
        }
    }

    private static FileInfo? GetOutputFile(FileInfo? fileInfo)
    {
        if (fileInfo == null)
        {
            return null;
        }

        if (!fileInfo.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            && !fileInfo.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
            && !fileInfo.Extension.Equals(".sarif", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Output file must be of type 'xml', type 'json' or type 'sarif'");
        }

        if (!Path.IsPathRooted(fileInfo.FullName))
        {
            return new FileInfo(Path.Combine(Directory.GetCurrentDirectory(), fileInfo.FullName));
        }

        return fileInfo;
    }
}
