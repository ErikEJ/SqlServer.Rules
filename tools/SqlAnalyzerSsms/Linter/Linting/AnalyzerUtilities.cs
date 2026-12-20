using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ErikEJ.DacFX.TSQLAnalyzer.Protocol;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;

namespace SqlAnalyzerSsms.Linter.Linting;

#pragma warning disable SA1309 // Field names should not begin with underscore - we prefer this for private fields
#pragma warning disable IDE1006 // Naming rule violation
internal sealed class AnalyzerUtilities : IDisposable
{
    private const int MaximumAutomaticAnalysisLength = 1_048_576;

    private static readonly Lazy<AnalyzerUtilities> _instance =
            new(() => new AnalyzerUtilities(), LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly ReentrantSemaphore _requestLock = ReentrantSemaphore.Create(
        initialCount: 1,
        joinableTaskContext: ThreadHelper.JoinableTaskContext,
        mode: ReentrantSemaphore.ReentrancyMode.NotRecognized);

    private Process? _serverProcess;
    private StreamWriter? _serverInput;
    private StreamReader? _serverOutput;

    public static AnalyzerUtilities Instance => _instance.Value;

    private static IList<string>? ParseAdditionalAnalyzers(string? additionalAnalyzers)
    {
        if (additionalAnalyzers is null || string.IsNullOrWhiteSpace(additionalAnalyzers))
        {
            return null;
        }

        var paths = additionalAnalyzers.Split(';');
        var result = new List<string>(paths.Length);
        foreach (var path in paths)
        {
            var trimmed = path.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result.Count > 0 ? result : null;
    }

    public async Task<List<SqlAnalyzerDiagnosticInfo>> AnalyzeAsync(string text, string? filePath, string rules, string sqlVersion, string? additionalAnalyzers = null, string? editorConfigPath = null, CancellationToken cancellationToken = default)
    {
        if (text == null)
        {
            return [];
        }

        if (text.Length > MaximumAutomaticAnalysisLength)
        {
            return
            [
                new SqlAnalyzerDiagnosticInfo(
                    new Microsoft.VisualStudio.RpcContracts.Utilities.Range(0, 0, 0, 1),
                    $"Automatic T-SQL analysis was skipped because the document exceeds {MaximumAutomaticAnalysisLength:N0} characters. Save the file and use Tools > Run T-SQL Analyzer to analyze it.",
                    "TSQLAnalyzer001",
                    null),
            ];
        }

        // Analyze the editor buffer content in-memory via server mode; no temp file is written.
        return await _requestLock.ExecuteAsync(
            () => AnalyzeWithServerModeAsync(text, filePath, rules, sqlVersion, additionalAnalyzers, editorConfigPath, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _requestLock.Dispose();
        this.ResetServerProcess();
    }

    private async ValueTask<List<SqlAnalyzerDiagnosticInfo>> AnalyzeWithServerModeAsync(string content, string? filePath, string rules, string sqlVersion, string? additionalAnalyzers, string? editorConfigPath, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!EnsureServerProcessStarted())
            {
                return [];
            }

            var request = new ServerRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Command = "analyze",
                Path = filePath,
                Content = content,
                Rules = string.IsNullOrWhiteSpace(rules) ? null : $"Rules:{rules}",
                SqlVersion = string.IsNullOrWhiteSpace(sqlVersion) ? null : sqlVersion,
                AdditionalAnalyzers = ParseAdditionalAnalyzers(additionalAnalyzers),
                EditorConfigPath = string.IsNullOrWhiteSpace(editorConfigPath) ? null : editorConfigPath!.Trim(),
            };

            var requestJson = JsonSerializer.Serialize(request);

            if (_serverInput is null)
            {
                throw new InvalidOperationException("Analyzer server input stream is not available.");
            }

            await _serverInput.WriteLineAsync(requestJson).ConfigureAwait(false);
            await _serverInput.FlushAsync().ConfigureAwait(false);

            var response = await ReadResponseAsync(request.Id, cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                return [];
            }

            if (!string.Equals(response.Status, "success", StringComparison.OrdinalIgnoreCase))
            {
                var errorMessage = string.IsNullOrWhiteSpace(response.Error) ? "Analysis failed without an error message." : response.Error;
                throw new InvalidOperationException($"Server mode analysis failed: {errorMessage}");
            }

            if (request.EditorConfigPath is not null && response.EditorConfigApplied != true)
            {
                throw new InvalidOperationException("The T-SQL Analyzer CLI did not confirm that the explicit EditorConfig file was applied. Update ErikEJ.DacFX.TSQLAnalyzer.Cli to a version that supports EditorConfig overrides, then retry analysis.");
            }

            if (response.Errors is { Count: > 0 })
            {
                foreach (var error in response.Errors)
                {
                    await new InvalidOperationException($"{error.Kind} {error.Code}: {error.Message}").LogAsync().ConfigureAwait(false);
                }
            }

            return ConvertProblemsToDiagnostics(response.Problems);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ObjectDisposedException)
        {
            ResetServerProcess();
            return [];
        }
        catch (InvalidOperationException)
        {
            ResetServerProcess();
            throw;
        }
        catch (IOException ex)
        {
            await ex.LogAsync().ConfigureAwait(false);
            ResetServerProcess();
            return [];
        }
    }

    private static List<SqlAnalyzerDiagnosticInfo> ConvertProblemsToDiagnostics(IList<ServerProblem>? problems)
    {
        if (problems is null || problems.Count == 0)
        {
            return [];
        }

        var diagnostics = new List<SqlAnalyzerDiagnosticInfo>(problems.Count);

        foreach (var problem in problems)
        {
            if (problem is null)
            {
                continue;
            }

            var startLine = Math.Max(problem.Line, 1) - 1;
            var startColumn = Math.Max(problem.Column, 1) - 1;
            var endLine = Math.Max(problem.EndLine, problem.Line) - 1;
            var endColumn = Math.Max(problem.EndColumn, problem.Column) - 1;
            var range = new Microsoft.VisualStudio.RpcContracts.Utilities.Range(
                startLine: startLine,
                startColumn: startColumn,
                endLine: endLine,
                endColumn: endColumn);

            var fullRule = string.IsNullOrWhiteSpace(problem.Rule) ? "unknown" : problem.Rule;
            var errorCode = fullRule;
            var separatorIndex = fullRule.LastIndexOf('.');

            if (separatorIndex > 0 && separatorIndex < fullRule.Length - 1)
            {
                errorCode = fullRule.Substring(separatorIndex + 1);
            }

            var message = string.IsNullOrWhiteSpace(problem.Message)
                ? fullRule
                : fullRule + ": " + problem.Message;

            Uri? helpLink = null;
            if (!string.IsNullOrWhiteSpace(problem.HelpLink)
                && Uri.TryCreate(problem.HelpLink, UriKind.Absolute, out var parsedHelpLink))
            {
                helpLink = parsedHelpLink;
            }

            diagnostics.Add(new SqlAnalyzerDiagnosticInfo(range, message, errorCode, helpLink));
        }

        return diagnostics;
    }

    private bool EnsureServerProcessStarted()
    {
        if (_serverProcess is not null && !_serverProcess.HasExited)
        {
            return true;
        }

        ResetServerProcess();

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = "tool exec ErikEJ.DacFX.TSQLAnalyzer.Cli --yes -- --server-mode",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        try
        {
            if (!process.Start())
            {
                process.Dispose();
                return false;
            }
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            throw new InvalidOperationException(message: ex.Message, innerException: ex);
        }

        _serverProcess = process;
        _serverInput = process.StandardInput;
        _serverOutput = process.StandardOutput;
        _ = DrainServerErrorAsync(process.StandardError);

        return true;
    }

    private async Task<ServerResponse?> ReadResponseAsync(string requestId, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await _serverOutput!.ReadLineAsync().WithCancellation(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                ResetServerProcess();
                return null;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ServerResponse? response;
            try
            {
                response = JsonSerializer.Deserialize<ServerResponse>(line, _jsonSerializerOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            if (response is null)
            {
                continue;
            }

            if (string.Equals(response.Id, requestId, StringComparison.Ordinal))
            {
                return response;
            }

            if (string.Equals(response.Status, "error", StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(response.Id) || string.Equals(response.Id, "unknown", StringComparison.OrdinalIgnoreCase)))
            {
                ResetServerProcess();
                return response;
            }
        }
    }

    private static async Task DrainServerErrorAsync(StreamReader errorReader)
    {
        try
        {
            while (true)
            {
                var line = await errorReader.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    await new InvalidOperationException($"Analyzer server stderr: {line}").LogAsync().ConfigureAwait(false);
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Process is shutting down.
        }
        catch (IOException)
        {
            // Process ended or stream closed.
        }
    }

    private void ResetServerProcess()
    {
        var process = _serverProcess;
        _serverProcess = null;

        try
        {
            _serverInput?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _serverOutput?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        _serverInput = null;
        _serverOutput = null;

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(1000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}
#pragma warning restore SA1309 // Field names should not begin with underscore
#pragma warning restore IDE1006 // Naming rule violation
