using System.Security.Cryptography;
using System.Text;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.Graph;

namespace ChilliCream.Build.Cache;

/// <summary>Builds a test project's dependency graph without caching test execution.</summary>
public sealed class BuildTestProject : Microsoft.Build.Utilities.Task, ICancelableTask
{
    private readonly object _gate = new();
    private BuildManager? _active;
    private volatile bool _cancelled;

    [Required]
    public string ProjectPath { get; set; } = "";

    public string GitDirectory { get; set; } = "";
    public string SolutionPath { get; set; } = "";

    public override bool Execute()
    {
        var globals = new Dictionary<string, string>(
            ((IBuildEngine6)BuildEngine).GetGlobalProperties(), StringComparer.OrdinalIgnoreCase);
        // The test host still receives the original correlation ID. It changes every run
        // and is only used for collecting test artifacts.
        globals.Remove("VSTestSessionCorrelationId");
        if (!globals.TryAdd("ChilliCreamBuildCacheInsideTestBuild", "true"))
        {
            Log.LogError("Recursive test builds are unsupported.");
            return false;
        }

        // Different MSBuild nodes can start test projects that share a dependency.
        // Serialize their graph builds within this checkout, releasing before tests run.
        var scope = string.IsNullOrEmpty(GitDirectory) ? SolutionPath : GitDirectory;
        if (OperatingSystem.IsWindows())
        {
            scope = scope.ToUpperInvariant();
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        using var mutex = new Mutex(false, $"ChilliCream.Build.Cache.Test.{hash}");
        try
        {
            while (!mutex.WaitOne(100))
            {
                if (_cancelled)
                {
                    return false;
                }
            }
        }
        catch (AbandonedMutexException)
        {
            // WaitOne acquired the lock after the previous build process exited.
        }

        try
        {
            return BuildGraph(globals);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private bool BuildGraph(Dictionary<string, string> globals)
    {
        using var collection = new ProjectCollection();
        using var manager = new BuildManager();
        var parameters = new BuildParameters(collection)
        {
            Loggers = [new ForwardLogger(Log)],
            MaxNodeCount = 1
        };
        var request = new GraphBuildRequestData(new ProjectGraphEntryPoint(ProjectPath, globals), ["Build"]);
        lock (_gate)
        {
            if (_cancelled)
            {
                return false;
            }

            _active = manager;
        }

        GraphBuildResult result;
        try
        {
            result = manager.Build(parameters, request);
        }
        finally
        {
            lock (_gate)
            {
                _active = null;
            }
        }

        if (result.Exception is not null)
        {
            Log.LogErrorFromException(result.Exception, true);
        }
        return result.OverallResult == BuildResultCode.Success && !Log.HasLoggedErrors;
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _cancelled = true;
            _active?.CancelAllSubmissions();
        }
    }

    private sealed class ForwardLogger(Microsoft.Build.Utilities.TaskLoggingHelper log) : ILogger
    {
        public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Normal;
        public string? Parameters { get; set; }
        public void Initialize(IEventSource source)
        {
            source.ErrorRaised += (_, e) => log.LogError(e.Subcategory, e.Code, e.HelpKeyword, e.File,
                e.LineNumber, e.ColumnNumber, e.EndLineNumber, e.EndColumnNumber, "{0}", e.Message);
            source.WarningRaised += (_, e) => log.LogWarning(e.Subcategory, e.Code, e.HelpKeyword, e.File,
                e.LineNumber, e.ColumnNumber, e.EndLineNumber, e.EndColumnNumber, "{0}", e.Message);
            source.MessageRaised += (_, e) =>
            {
                if (e.Message?.StartsWith(BuildCacheSession.LogPrefix, StringComparison.Ordinal) == true
                    && e.Importance == MessageImportance.High)
                {
                    log.LogMessage(e.Importance, "{0}", e.Message);
                }
            };
        }
        public void Shutdown() { }
    }
}
