using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ErikEJ.DacFX.TSQLAnalyzer.Protocol;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.Languages;
using Microsoft.VisualStudio.RpcContracts.DiagnosticManagement;
using Microsoft.VisualStudio.Threading;

namespace SqlAnalyzer;

#pragma warning disable VSEXTPREVIEW_SETTINGS // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

/// <summary>
/// Helper class for running analyzer on a string or file.
/// </summary>
internal sealed class AnalyzerUtilities : IDisposable
{
    private const int MaximumAutomaticAnalysisLength = 1_048_576;

    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly AsyncSemaphore requestLock = new(1);
    private Process? serverProcess;
    private StreamWriter? serverInput;
    private StreamReader? serverOutput;

    /// <summary>
    /// Runs SQL analyzer on a file uri and returns diagnostic entries.
    /// </summary>
    /// <param name="fileUri">File uri to run SQL analyzer on.</param>
    /// <param name="rules">Rules to apply for the analyzer.</param>
    /// <param name="sqlVersion">SQL version to use for analysis.</param>
    /// <param name="additionalAnalyzers">Semicolon-separated list of additional analyzer DLL paths.</param>
    /// <param name="editorConfigPath">Optional explicit EditorConfig file path.</param>
    /// <param name="reportErrorsAsync">Reports errors that left part of the script unanalyzed.</param>
    /// <param name="cancellationToken">Cancellation token to monitor.</param>
    /// <returns>an enumeration of <see cref="DocumentDiagnostic"/> entries for warnings in the SQL file.</returns>
    public async Task<IEnumerable<DocumentDiagnostic>> RunAnalyzerOnFileAsync(Uri fileUri, string? rules, string? sqlVersion, string? additionalAnalyzers, string? editorConfigPath, Func<IList<ServerError>, Task> reportErrorsAsync, CancellationToken cancellationToken)
    {
        var serverDiagnostics = await AnalyzeWithServerModeAsync(fileUri.LocalPath, content: null, rules, sqlVersion, additionalAnalyzers, editorConfigPath, reportErrorsAsync, cancellationToken);
        return CreateDocumentDiagnosticsForClosedDocument(fileUri, serverDiagnostics);
    }

    /// <summary>
    /// Runs SQL analyzer on a given text document and returns diagnostic entries.
    /// </summary>
    /// <param name="textDocument">Document to run SQL analyzer on.</param>
    /// <param name="rules">Rules to apply for the analyzer.</param>
    /// <param name="sqlVersion">SQL version to use for analysis.</param>
    /// <param name="additionalAnalyzers">Semicolon-separated list of additional analyzer DLL paths.</param>
    /// <param name="editorConfigPath">Optional explicit EditorConfig file path.</param>
    /// <param name="reportErrorsAsync">Reports errors that left part of the script unanalyzed.</param>
    /// <param name="cancellationToken">Cancellation token to monitor.</param>
    /// <returns>an enumeration of <see cref="DocumentDiagnostic"/> entries for warnings in the SQL file.</returns>
    public async Task<IEnumerable<DocumentDiagnostic>> RunAnalyzerOnDocumentAsync(ITextDocumentSnapshot textDocument, string? rules, string? sqlVersion, string? additionalAnalyzers, string? editorConfigPath, Func<IList<ServerError>, Task> reportErrorsAsync, CancellationToken cancellationToken)
    {
        if (textDocument.Length > MaximumAutomaticAnalysisLength)
        {
            return
            [
                new DocumentDiagnostic(
                    new TextRange(textDocument, 0, 1),
                    $"Automatic T-SQL analysis was skipped because the document exceeds {MaximumAutomaticAnalysisLength:N0} characters. Save the file and use Tools > Run T-SQL Analyzer to analyze it.")
                {
                    ErrorCode = "TSQLAnalyzer001",
                    Severity = DiagnosticSeverity.Warning,
                    ProviderName = Strings.AnalyzerWindowName,
                },
            ];
        }

        var content = textDocument.Text.CopyToString();

        // Analyze the editor buffer content in-memory via server mode; no temp file is written.
        var sourcePath = textDocument.Uri.IsFile ? textDocument.Uri.LocalPath : null;
        var serverDiagnostics = await AnalyzeWithServerModeAsync(sourcePath, content, rules, sqlVersion, additionalAnalyzers, editorConfigPath, reportErrorsAsync, cancellationToken);
        return CreateDocumentDiagnosticsForOpenDocument(textDocument, serverDiagnostics);
    }

    private static IList<string>? ParseAdditionalAnalyzers(string? additionalAnalyzers)
    {
        if (string.IsNullOrWhiteSpace(additionalAnalyzers))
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

    private async Task<IEnumerable<SqlAnalyzerDiagnosticInfo>> AnalyzeWithServerModeAsync(string? path, string? content, string? rules, string? sqlVersion, string? additionalAnalyzers, string? editorConfigPath, Func<IList<ServerError>, Task> reportErrorsAsync, CancellationToken cancellationToken)
    {
        using var lockReleaser = await this.requestLock.EnterAsync(cancellationToken);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!this.EnsureServerProcessStarted())
            {
                return [];
            }

            var request = new ServerRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Command = "analyze",
                Path = path,
                Content = content,
                Rules = string.IsNullOrWhiteSpace(rules) ? null : $"Rules:{rules}",
                SqlVersion = string.IsNullOrWhiteSpace(sqlVersion) ? null : sqlVersion,
                AdditionalAnalyzers = ParseAdditionalAnalyzers(additionalAnalyzers),
                EditorConfigPath = string.IsNullOrWhiteSpace(editorConfigPath) ? null : editorConfigPath.Trim(),
            };

            var requestJson = JsonSerializer.Serialize(request);

            if (this.serverInput is null)
            {
                throw new InvalidOperationException("Analyzer server input stream is not available.");
            }

            if (this.serverOutput is null)
            {
                throw new InvalidOperationException("Analyzer server output stream is not available.");
            }

            await this.serverInput.WriteLineAsync(requestJson);
            await this.serverInput.FlushAsync(cancellationToken);

            var response = await this.ReadResponseAsync(request.Id, cancellationToken);
            if (response is null)
            {
                return [];
            }

            if (!string.Equals(response.Status, "success", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(response.Error) ? "Analysis failed without an error message." : response.Error);
            }

            if (request.EditorConfigPath is not null && response.EditorConfigApplied != true)
            {
                throw new InvalidOperationException("The T-SQL Analyzer CLI did not confirm that the explicit EditorConfig file was applied. Update ErikEJ.DacFX.TSQLAnalyzer.Cli to a version that supports EditorConfig overrides, then retry analysis.");
            }

            if (response.Errors is { Count: > 0 })
            {
                await reportErrorsAsync(response.Errors);
            }

            return ConvertProblemsToDiagnostics(response.Problems);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ObjectDisposedException)
        {
            this.ResetServerProcess();
            return [];
        }
        catch (InvalidOperationException)
        {
            this.ResetServerProcess();
            throw;
        }
        catch (IOException)
        {
            this.ResetServerProcess();
            return [];
        }
    }

    private static IEnumerable<SqlAnalyzerDiagnosticInfo> ConvertProblemsToDiagnostics(IList<ServerProblem>? problems)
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
            var range = new Microsoft.VisualStudio.RpcContracts.Utilities.Range(startLine, startColumn, endLine, endColumn);

            var fullRule = string.IsNullOrWhiteSpace(problem.Rule) ? "unknown" : problem.Rule;
            var errorCode = fullRule;
            var separatorIndex = fullRule.LastIndexOf('.');

            if (separatorIndex > 0 && separatorIndex < fullRule.Length - 1)
            {
                errorCode = fullRule.Substring(separatorIndex + 1);
            }

            var message = problem.Message;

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
        if (this.serverProcess is not null && !this.serverProcess.HasExited)
        {
            return true;
        }

        this.ResetServerProcess();

        var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "tool exec ErikEJ.DacFX.TSQLAnalyzer.Cli -- --server-mode",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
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

        this.serverProcess = process;
        this.serverInput = process.StandardInput;
        this.serverOutput = process.StandardOutput;
        _ = DrainServerErrorAsync(process.StandardError);

        return true;
    }

    private async Task<ServerResponse?> ReadResponseAsync(string requestId, CancellationToken cancellationToken)
    {
        while (true)
        {
            var output = this.serverOutput;
            if (output is null)
            {
                return null;
            }

            var line = await output.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                this.ResetServerProcess();
                return null;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ServerResponse? response;
            try
            {
                response = JsonSerializer.Deserialize<ServerResponse>(line, JsonSerializerOptions);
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
                this.ResetServerProcess();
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
                var line = await errorReader.ReadLineAsync(CancellationToken.None);
                if (line is null)
                {
                    break;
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
        var process = this.serverProcess;
        this.serverProcess = null;

        try
        {
            this.serverInput?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            this.serverOutput?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        this.serverInput = null;
        this.serverOutput = null;

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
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

    private static IEnumerable<DocumentDiagnostic> CreateDocumentDiagnosticsForOpenDocument(ITextDocumentSnapshot document, IEnumerable<SqlAnalyzerDiagnosticInfo> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            var startindex = document.Lines[diagnostic.Range.StartLine].Text.Start.Offset;
            if (diagnostic.Range.StartColumn >= 0)
            {
                startindex += diagnostic.Range.StartColumn;
            }

            var endIndex = document.Lines[diagnostic.Range.EndLine].Text.Start.Offset;
            if (diagnostic.Range.EndColumn >= 0)
            {
                endIndex += diagnostic.Range.EndColumn;
            }

            yield return new DocumentDiagnostic(new TextRange(document, startindex, endIndex - startindex), diagnostic.Message)
            {
                ErrorCode = diagnostic.ErrorCode,
                Severity = DiagnosticSeverity.Warning,
                ProviderName = Strings.AnalyzerWindowName,
                HelpLink = diagnostic.HelpLink?.ToString(),
            };
        }
    }

    public void Dispose()
    {
        requestLock.Dispose();
        this.ResetServerProcess();
    }

    private static IEnumerable<DocumentDiagnostic> CreateDocumentDiagnosticsForClosedDocument(Uri fileUri, IEnumerable<SqlAnalyzerDiagnosticInfo> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            yield return new DocumentDiagnostic(fileUri, diagnostic.Range, diagnostic.Message)
            {
                ErrorCode = diagnostic.ErrorCode,
                Severity = DiagnosticSeverity.Warning,
                ProviderName = Strings.AnalyzerWindowName,
                HelpLink = diagnostic.HelpLink?.ToString(),
            };
        }
    }
}
