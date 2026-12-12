using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SqlAnalyzerCli.Services;

namespace SqlServer.Rules.Tests.Docs;

[TestClass]
[TestCategory("Analyzer")]
public class AnalyzerToolsTests
{
    [TestMethod]
    public async Task ReturnsTypedFindingsForValidScript()
    {
        var response = await AnalyzerTools.FindSqlScriptProblems("CREATE PROCEDURE dbo.TestProc AS SELECT * FROM sys.objects;");

        Assert.AreEqual("success", response.Status);
        Assert.IsNull(response.Error);
        Assert.IsNull(response.Errors);
        Assert.IsNotNull(response.Problems);
        var problem = response.Problems.First(p => p.Rule == "SqlServer.Rules.SRD0006");
        Assert.AreEqual(1, problem.Line);
        Assert.IsTrue(problem.Column > 0);
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.Message));
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.Severity));
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.HelpLink));
    }

    [TestMethod]
    public async Task ReturnsModelErrorsInsteadOfCleanResult()
    {
        var response = await AnalyzerTools.FindSqlScriptProblems("CREATE PROCEDURE dbo.TestProc AS RAISERROR 13001 'Removed syntax';");

        Assert.AreEqual("success", response.Status);
        Assert.IsNotNull(response.Errors);
        Assert.IsTrue(response.Errors.Any(e => e.Kind == "model" && e.Code == "SQL46010" && !string.IsNullOrWhiteSpace(e.Message)));
    }

    [TestMethod]
    public async Task PreservesFindingsAlongsideModelErrors()
    {
        var response = await AnalyzerTools.FindSqlScriptProblems("CREATE PROCEDURE dbo.TestProc AS SELECT * FROM sys.objects;\nGO\nCREATE PROCEDURE dbo.InvalidProc AS RAISERROR 13001 'Removed syntax';");

        Assert.AreEqual("success", response.Status);
        Assert.IsNotNull(response.Errors);
        Assert.IsTrue(response.Errors.Any(e => e.Kind == "model" && e.Code == "SQL46010"));
        Assert.IsNotNull(response.Problems);
        Assert.IsTrue(response.Problems.Any(p => p.Rule == "SqlServer.Rules.SRD0006"));
    }

    [TestMethod]
    public async Task ReturnsErrorForMissingScript()
    {
        var response = await AnalyzerTools.FindSqlScriptProblems(" ");

        Assert.AreEqual("error", response.Status);
        Assert.AreEqual("No script specified, make sure to select one.", response.Error);
        Assert.IsNull(response.Problems);
    }

    [TestMethod]
    public async Task AnalyzesFileAndRecursiveFolderWithSourceLocations()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(directory, "nested");
        Directory.CreateDirectory(nested);
        var file = Path.Combine(nested, "procedure.sql");
        var uppercaseFile = Path.Combine(nested, "uppercase.SQL");
        try
        {
            await File.WriteAllTextAsync(file, "CREATE PROCEDURE dbo.TestProc AS SELECT * FROM sys.objects;");
            await File.WriteAllTextAsync(uppercaseFile, "CREATE PROCEDURE dbo.UppercaseProc AS SELECT * FROM sys.objects;");
            await File.WriteAllTextAsync(Path.Combine(nested, "ignored.dacpac"), "not a dacpac");
            foreach (var path in new[] { file, uppercaseFile, directory })
            {
                var response = await AnalyzerTools.FindSqlPathProblems(path);
                Assert.AreEqual("success", response.Status, response.Error);
                Assert.IsNull(response.Errors);
                Assert.IsNotNull(response.Problems);
                foreach (var expectedFile in path == directory ? new[] { file, uppercaseFile } : new[] { path })
                {
                    Assert.IsTrue(response.Problems.Any(p => p.Rule == "SqlServer.Rules.SRD0006" && p.File == expectedFile));
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task AnalyzesDacpac()
    {
        var path = Path.GetFullPath("../../../../../tools/SqlAnalyzerCli/testfiles/Chinook.dacpac", AppContext.BaseDirectory);
        var response = await AnalyzerTools.FindSqlPathProblems(path);

        Assert.AreEqual("success", response.Status, response.Error);
        Assert.IsNotNull(response.Problems);
        Assert.IsTrue(response.Problems.Count > 0);
    }

    [TestMethod]
    public async Task RejectsInvalidPaths()
    {
        var missing = await AnalyzerTools.FindSqlPathProblems(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var empty = await AnalyzerTools.FindSqlPathProblems(" ");
        var unsupported = await AnalyzerTools.FindSqlPathProblems(Path.GetFullPath("../../../../../tools/SqlAnalyzerCli/readme.md", AppContext.BaseDirectory));

        Assert.AreEqual("error", missing.Status);
        Assert.AreEqual("error", empty.Status);
        Assert.AreEqual("error", unsupported.Status);
    }

    [TestMethod]
    public void ExplainsRulesAndRejectsUnknownIds()
    {
        var rule = AnalyzerTools.ExplainSqlRule("srd0006");
        Assert.AreEqual("success", rule.Status);
        Assert.AreEqual("SqlServer.Rules.SRD0006", rule.Rule);
        Assert.IsFalse(string.IsNullOrWhiteSpace(rule.Name));
        Assert.IsFalse(string.IsNullOrWhiteSpace(rule.Description));
        StringAssert.EndsWith(rule.HelpLink, "/docs/Design/SRD0006.md", StringComparison.Ordinal);

        var fullId = AnalyzerTools.ExplainSqlRule("SqlServer.Rules.SRD0006");
        Assert.AreEqual(rule.HelpLink, fullId.HelpLink);

        var microsoft = AnalyzerTools.ExplainSqlRule("SR0001");
        Assert.AreEqual("success", microsoft.Status);
        StringAssert.StartsWith(microsoft.HelpLink, "https://learn.microsoft.com/", StringComparison.Ordinal);

        Assert.AreEqual("error", AnalyzerTools.ExplainSqlRule("SRD9999").Status);
        Assert.AreEqual("error", AnalyzerTools.ExplainSqlRule(" ").Status);
    }
}
