using Microsoft.VisualStudio.TestTools.UnitTesting;
using SqlServer.Rules.Tests.Helpers;

namespace SqlServer.Rules.Tests.Design;

[TestClass]
public class SRD0006Tests : TestModel
{
    public SRD0006Tests()
        : base(TestConstants.SqlServerRules)
    {
    }

    [TestMethod]
    public void SelectStarBeginEndBlock()
    {
        TestFiles.Add("../../../../../sqlprojects/TSQLSmellsTest/TestSelectStarBeginEndBlock.sql");

        ExpectedProblems.Add(new TestProblem(6, 9, "SqlServer.Rules.SRD0006"));
        ExpectedProblems.Add(new TestProblem(3, 1, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(4, 1, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(4, 13, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(5, 1, "SqlServer.Rules.SRD0067"));
        ExpectedProblems.Add(new TestProblem(7, 1, "SqlServer.Rules.SRD0067"));

        RunTest();
    }
}
