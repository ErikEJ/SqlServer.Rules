using System;
using System.IO;
using System.Linq;
using System.Text;
using ErikEJ.DacFX.TSQLAnalyzer;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SqlServer.Rules.Tests.Docs;

[TestClass]
[TestCategory("Analyzer")]
public class ModelErrorRecoveryTests
{
    [TestMethod]
    public void ValidFilesAreAnalyzedAfterModelErrorsRegardlessOfInputOrder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ModelErrorRecovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var validPath = Path.Combine(directory, "a.sql");
            var invalidPath = Path.Combine(directory, "b.sql");
            File.WriteAllText(
                validPath,
                "CREATE PROCEDURE dbo.A AS\nBEGIN\n  UPDATE dbo.T SET Id = 1;\nEND",
                new UTF8Encoding(true));
            File.WriteAllText(invalidPath, "SELECT @missing;", new UTF8Encoding(true));

            foreach (var scripts in new[] { new[] { invalidPath, validPath }, new[] { validPath, invalidPath } })
            {
                var result = new AnalyzerFactory(new AnalyzerOptions
                {
                    Scripts = [.. scripts],
                    SqlVersion = SqlServerVersion.Sql160,
                }).Analyze();

                Assert.AreEqual(1, result.ModelErrors.Count);
                Assert.IsTrue(result.ModelErrors.ContainsKey(invalidPath));
                Assert.IsTrue(result.ModelErrors[invalidPath].Messages.Any(m => m.Number == 70590));
                Assert.IsTrue(result.Result!.AnalysisSucceeded);

                foreach (var ruleId in new[]
                {
                    "SqlServer.Rules.SRP0005",
                    "SqlServer.Rules.SRD0068",
                    "SqlServer.Rules.SRD0018",
                })
                {
                    Assert.IsTrue(
                        result.Result.Problems.Any(p => p.RuleId == ruleId && p.SourceName == validPath),
                        $"Expected {ruleId} to be reported for {validPath}.");
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
