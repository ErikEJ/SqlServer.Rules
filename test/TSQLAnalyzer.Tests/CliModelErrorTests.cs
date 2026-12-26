using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ErikEJ.DacFX.TSQLAnalyzer;
using ErikEJ.SqlAnalyzer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SqlServer.Rules.Tests.Docs;

[TestClass]
[TestCategory("Analyzer")]
public class CliModelErrorTests
{
    private string directory = null!;

    [TestInitialize]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "CliModelErrors-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public async Task OnlySpecifiedModelErrorsAreIgnored()
    {
        var withoutOption = await RunCli("-t", "SELECT @missing;");
        Assert.AreEqual(1, withoutOption.ExitCode);
        StringAssert.Contains(withoutOption.Output, "SQL70590", StringComparison.Ordinal);

        var ignored = await RunCli("-t", "SELECT @missing;", "-e", "sql70590,SQL46010");
        Assert.AreEqual(0, ignored.ExitCode, ignored.Output);
        StringAssert.Contains(ignored.Output, "warning:", StringComparison.Ordinal);
        StringAssert.Contains(ignored.Output, "SQL70590", StringComparison.Ordinal);
        StringAssert.Contains(ignored.Output, "ignored for exit code", StringComparison.Ordinal);

        var otherCode = await RunCli("-t", "SELECT @missing;", "--ignore-model-error", "SQL46010");
        Assert.AreEqual(1, otherCode.ExitCode);
        StringAssert.Contains(otherCode.Output, "SQL70590", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task MultipleCodesCanBeIgnoredWithoutIgnoringOtherErrors()
    {
        const string syntaxError = "CREATE PROCEDURE dbo.InvalidProc AS RAISERROR 13001 'Removed syntax';";
        var ignored = await RunCli("-t", syntaxError, "-e", "SQL70590,SQL46010");
        Assert.AreEqual(0, ignored.ExitCode, ignored.Output);
        StringAssert.Contains(ignored.Output, "SQL46010", StringComparison.Ordinal);
        StringAssert.Contains(ignored.Output, "warning:", StringComparison.Ordinal);

        var unignored = await RunCli("-t", "SELECT 'unterminated", "-e", "SQL70590,SQL46010");
        Assert.AreEqual(1, unignored.ExitCode, unignored.Output);
        StringAssert.Contains(unignored.Output, "SQL46030", StringComparison.Ordinal);
        StringAssert.Contains(unignored.Output, "error:", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task BaselineSuppressesFindingsButNotNewFindingsOrUnignoredModelErrors()
    {
        var sqlPath = Path.Combine(directory, "query.sql");
        var baselinePath = Path.Combine(directory, "baseline.json");
        var sarifPath = Path.Combine(directory, "report.sarif");
        const string query = "SELECT * FROM sys.objects WHERE object_id <> @missing;";
        await File.WriteAllTextAsync(sqlPath, query, new UTF8Encoding(true));

        var update = await RunCli("-i", sqlPath, "--baseline", baselinePath, "--update-baseline", "-e", "SQL70590");
        Assert.AreEqual(0, update.ExitCode, update.Output);
        Assert.IsTrue(File.Exists(baselinePath));

        var baselined = await RunCli("-i", sqlPath, "--baseline", baselinePath, "--ignore-model-error", "SQL70590", "-o", sarifPath);
        Assert.AreEqual(0, baselined.ExitCode, baselined.Output);
        using (var sarif = JsonDocument.Parse(await File.ReadAllTextAsync(sarifPath)))
        {
            Assert.AreEqual(0, sarif.RootElement.GetProperty("runs")[0].GetProperty("results").GetArrayLength());
        }

        var unignored = await RunCli("-i", sqlPath, "--baseline", baselinePath);
        Assert.AreEqual(1, unignored.ExitCode);
        StringAssert.Contains(unignored.Output, "SQL70590", StringComparison.Ordinal);

        await File.WriteAllTextAsync(sqlPath, query + "\n" + query, new UTF8Encoding(true));
        var newFinding = await RunCli("-i", sqlPath, "--baseline", baselinePath, "-e", "SQL70590");
        Assert.AreEqual(1, newFinding.ExitCode);
        StringAssert.Contains(newFinding.Output, "SqlServer.Rules.SRD0006", StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task FindingsInSeveralFilesWithIgnoredModelErrorsFailAndCanBeBaselined()
    {
        var scripts = Path.Combine(directory, "scripts");
        var baselinePath = Path.Combine(directory, "baseline.json");
        Directory.CreateDirectory(scripts);
        foreach (var name in new[] { "one", "two" })
        {
            await File.WriteAllTextAsync(Path.Combine(scripts, name + ".sql"), $"SELECT * FROM dbo.{name} WHERE Id = @id;", new UTF8Encoding(true));
        }

        var result = await RunCli("-i", scripts, "-e", "SQL70590");
        Assert.AreEqual(1, result.ExitCode, result.Output);
        Assert.AreEqual(2, result.Output.Split("SqlServer.Rules.SRD0006").Length - 1, result.Output);
        Assert.AreEqual(2, result.Output.Split("SQL70590").Length - 1, result.Output);

        var update = await RunCli("-i", scripts, "-e", "SQL70590", "--baseline", baselinePath, "--update-baseline");
        Assert.AreEqual(0, update.ExitCode, update.Output);
        StringAssert.Contains(await File.ReadAllTextAsync(baselinePath), "two.sql", StringComparison.Ordinal);

        var baselined = await RunCli("-i", scripts, "-e", "SQL70590", "--baseline", baselinePath);
        Assert.AreEqual(0, baselined.ExitCode, baselined.Output);
    }

    [TestMethod]
    public void FindingsAreReportedWhenAnalysisFails()
    {
        var analyzerOptions = new AnalyzerOptions { Script = "SELECT * FROM dbo.T;" };
        var result = new AnalyzerFactory(analyzerOptions).Analyze();
        Assert.IsTrue(result.AnalysisSucceeded);
        Assert.IsTrue(result.Problems.Count > 0);
        typeof(AnalyzerResult).GetProperty(nameof(AnalyzerResult.AnalysisSucceeded))!.SetValue(result, false);
        analyzerOptions.OutputFile = new FileInfo(Path.Combine(directory, "report.json"));
        analyzerOptions.BaselinePath = Path.Combine(directory, "baseline.json");
        analyzerOptions.UpdateBaseline = true;
        analyzerOptions.Format = true;

        var originalOutput = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            var exitCode = Program.ReportResult(new CliAnalyzerOptions { NoLogo = true }, analyzerOptions, result, new HashSet<string>(), Stopwatch.StartNew());
            Assert.AreEqual(1, exitCode);
            StringAssert.Contains(output.ToString(), "SqlServer.Rules.SRD0006", StringComparison.Ordinal);
            Assert.DoesNotContain("Writing baseline", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Writing report", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("PREVIEW: Formatting", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Console.SetOut(originalOutput);
        }
    }

    [TestMethod]
    public async Task InvalidModelErrorCodesFail()
    {
        foreach (var value in new[] { "70590", "SQL", "SQL70590,", "SQL*" })
        {
            var result = await RunCli("-t", "SELECT 1;", "-e", value);
            Assert.AreEqual(1, result.ExitCode, value);
            StringAssert.Contains(result.Output, "Invalid model error code", StringComparison.Ordinal);
        }

        foreach (var option in new[] { "-e", "--ignore-model-error" })
        {
            var result = await RunCli("-t", "SELECT 1;", option);
            Assert.AreEqual(1, result.ExitCode, option);
            StringAssert.Contains(result.Output, "requires a code", StringComparison.Ordinal);
        }
    }

    private async Task<(int ExitCode, string Output)> RunCli(params string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        startInfo.ArgumentList.Add("-n");
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }
}
