using System.Linq;
using Microsoft.SqlServer.Dac.CodeAnalysis;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SqlServer.Rules.Tests.Helpers;

namespace SqlServer.Rules.Tests.Design;

[TestClass]
public class SRD0067Tests : TestModel
{
    public SRD0067Tests()
        : base(TestConstants.SqlServerRules)
    {
    }

    [TestMethod]
    public void Capitalize()
    {
        TestFiles.Add("../../../../../sqlprojects/TSQLSmellsTest/KeywordCapitalize.sql");

        ExpectedProblems.Add(new TestProblem(17, 17, "SqlServer.Rules.SRD0039"));
        ExpectedProblems.Add(new TestProblem(11, 2, "SqlServer.Rules.SRD0098"));
        ExpectedProblems.Add(new TestProblem(18, 21, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(15, 1, "SqlServer.Rules.SRN0006"));
        ExpectedProblems.Add(new TestProblem(15, 1, "SqlServer.Rules.SRP0005"));
        ExpectedProblems.Add(new TestProblem(19, 3, "SqlServer.Rules.SRP0006"));
        ExpectedProblems.Add(new TestProblem(1, 1, "SqlServer.Rules.SRD0002"));
        ExpectedProblems.Add(new TestProblem(1, 1, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(1, 8, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(3, 17, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(3, 21, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(1, 1, "SqlServer.Rules.SRN0006"));
        ExpectedProblems.Add(new TestProblem(1, 1, "SqlServer.Rules.SRP0020"));
        ExpectedProblems.Add(new TestProblem(9, 1, "SqlServer.Rules.SRD0002"));
        ExpectedProblems.Add(new TestProblem(11, 5, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(9, 1, "SqlServer.Rules.SRN0006"));
        ExpectedProblems.Add(new TestProblem(9, 1, "SqlServer.Rules.SRP0020"));

        RunTest();
    }

    [TestMethod]
    public void ReportsEachKeywordRange()
    {
        using var model = new TSqlModel(SqlServerVersion.Sql150, new TSqlModelOptions());
        model.AddOrUpdateObjects("CREATE PROCEDURE dbo.Example\nAS\n    select 1 as ExampleValue\n    where 1 = 1;\n", "Example.sql", new TSqlObjectOptions());
        var result = new CodeAnalysisServiceFactory().CreateAnalysisService(model.Version).Analyze(model);
        var ranges = result.Problems
            .Where(problem => problem.RuleId == "SqlServer.Rules.SRD0067")
            .Select(problem =>
            {
                var fragment = problem.Fragment;
                var lastToken = fragment.ScriptTokenStream[fragment.LastTokenIndex];
                return (problem.StartLine, problem.StartColumn, lastToken.Line, lastToken.Column + lastToken.Text.Length);
            })
            .ToArray();

        CollectionAssert.AreEquivalent(new[] { (3, 5, 3, 11), (3, 14, 3, 16), (4, 5, 4, 10) }, ranges);
    }
}
