using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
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

    [TestMethod]
    public void FilesWithModelErrorsKeepTheirOwnProblems()
    {
        const string selectStarRuleId = "SqlServer.Rules.SRD0006";
        var directory = Path.Combine(Path.GetTempPath(), "ModelErrorRecovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var paths = new[] { "one.sql", "two.sql", "valid.sql" }.Select(name => Path.Combine(directory, name)).ToArray();
            File.WriteAllText(paths[0], "SELECT * FROM dbo.Ship WHERE Id = @id;", new UTF8Encoding(true));
            File.WriteAllText(paths[1], "SELECT * FROM dbo.Port WHERE Id = @id;", new UTF8Encoding(true));
            File.WriteAllText(paths[2], "SELECT * FROM dbo.Crew;", new UTF8Encoding(true));
            var xmlPath = Path.Combine(directory, "report.xml");

            AnalyzerResult Analyze(string[] scripts, string outputPath = null) => new AnalyzerFactory(new AnalyzerOptions
            {
                Scripts = [.. scripts],
                SqlVersion = SqlServerVersion.Sql160,
                OutputFile = outputPath == null ? null : new FileInfo(outputPath),
            }).Analyze();

            static string[] Describe(IEnumerable<AnalyzerResult> results) => results
                .SelectMany(r => r.Problems)
                .Select(p => $"{p.SourceName}({p.StartLine},{p.StartColumn}): {p.RuleId}")
                .ToArray();

            var result = Analyze(paths, xmlPath);

            CollectionAssert.AreEquivalent(paths[..2], result.ModelErrors.Keys);
            Assert.IsTrue(result.AnalysisSucceeded);
            Assert.IsTrue(paths.All(path => result.Problems.Count(p => p.RuleId == selectStarRuleId && p.SourceName == path) == 1));
            CollectionAssert.AreEquivalent(Describe(paths.Select(path => Analyze([path]))), Describe([result]));

            StringAssert.Contains(File.ReadAllText(Path.Combine(directory, "report.errors.txt")), "SQL70590", StringComparison.Ordinal);

            var xmlProblems = XDocument.Load(xmlPath).Root!.Elements("Problem").ToList();
            Assert.AreEqual(result.Problems.Count, xmlProblems.Count);
            foreach (var problem in xmlProblems)
            {
                CollectionAssert.AreEqual(
                    xmlProblems[0].Elements().Select(e => e.Name).ToList(),
                    problem.Elements().Select(e => e.Name).ToList());
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
