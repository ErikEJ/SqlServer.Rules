using Microsoft.VisualStudio.Shell.Interop;
using SqlAnalyzerSsms.Linter.Linting;

namespace SqlAnalyzerSsms.Linter.ErrorList
{
    /// <summary>
    /// Represents an error in the error list.
    /// </summary>
    internal sealed class SqlLintError
    {
        public string FilePath { get; }

        public string DocumentName { get; }

        public int Line { get; }

        public int Column { get; }

        public string Message { get; }

        public string ErrorCode { get; }

        public string Description { get; }

        public string HelpLink { get; }

        public string ProjectName { get; }

        public __VSERRORCATEGORY Severity { get; }

        public SqlLintError(SqlAnalyzerDiagnosticInfo violation, string filePath, string projectName)
        {
            FilePath = filePath;

            // DocumentName must be the document moniker (same value as FilePath) so the Error List
            // "Current Document" scope filter matches the active window and rows are not hidden.
            DocumentName = filePath;
            Line = violation.Range.StartLine;
            Column = violation.Range.StartColumn;
            Message = violation.Message;
            ErrorCode = violation.ErrorCode;
            Description = violation.Message;
            HelpLink = violation.HelpLink?.ToString() ?? string.Empty;
            Severity = GetSeverity(violation.Severity);
            ProjectName = projectName;
        }

        public SqlLintError(
            string filePath,
            string documentName,
            int line,
            int column,
            string errorCode,
            string message,
            string description,
            string helpLink,
            string projectName,
            DiagnosticSeverity severity)
        {
            FilePath = filePath;
            DocumentName = documentName;
            Line = line;
            Column = column;
            ErrorCode = errorCode;
            Message = message;
            Description = description ?? string.Empty;
            HelpLink = helpLink ?? string.Empty;
            Severity = GetSeverity(severity);
            ProjectName = projectName;
        }

        private static __VSERRORCATEGORY GetSeverity(DiagnosticSeverity severity)
        {
            return severity switch
            {
                DiagnosticSeverity.Error => __VSERRORCATEGORY.EC_ERROR,
                DiagnosticSeverity.Warning => __VSERRORCATEGORY.EC_WARNING,
                _ => __VSERRORCATEGORY.EC_MESSAGE,
            };
        }
    }
}
