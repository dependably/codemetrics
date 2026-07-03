namespace CodeMetrics;

/// <summary>
/// Applies the resolved <c>.dependably</c> exceptions to codemetrics's per-metric threshold gate
/// (spec §6). A metric violation (a method/type value breaching its <c>--fail-on</c> / <c>rules</c>
/// threshold) is a *finding* whose rule id is the metric name (<c>cyclomatic</c>, <c>lcom4</c>, …);
/// an exception whose <c>rule</c> matches that metric and whose <c>path</c>/<c>symbol</c>/<c>id</c>
/// selectors match the offending location suppresses it, so it no longer gates the run. Suppressed
/// violations are still counted (for the stderr summary); unused and expired exceptions are reported
/// so they don't rot. codemetrics findings never carry a <c>package</c> selector.
/// </summary>
public sealed class ExceptionApplier
{
    private readonly IReadOnlyList<DependablyException> _live;
    private readonly IReadOnlyList<DependablyException> _expired;
    private readonly HashSet<DependablyException> _used = [];
    private readonly object _gate = new();

    public ExceptionApplier(IReadOnlyList<DependablyException>? exceptions, DateOnly today)
    {
        var all = exceptions ?? [];
        _live = all.Where(e => !DependablyExceptions.IsExpired(e, today)).ToList();
        _expired = all.Where(e => DependablyExceptions.IsExpired(e, today)).ToList();
    }

    /// <summary>Number of metric violations suppressed by a matching exception this run.</summary>
    public int Suppressed { get; private set; }

    /// <summary>True when at least one exception is configured (live or expired).</summary>
    public bool HasExceptions => _live.Count > 0 || _expired.Count > 0;

    /// <summary>
    /// True when a metric violation should be suppressed (not gate). <paramref name="metric"/> is the
    /// rule id; <paramref name="filePath"/> is the repo-relative path; <paramref name="symbol"/> is the
    /// <c>Type.Member</c> (methods) or <c>Type</c> (types) code location. Increments
    /// <see cref="Suppressed"/> and records the matched exception as used when it fires.
    /// </summary>
    public bool IsSuppressed(string metric, string? filePath, string? symbol)
    {
        if (_live.Count == 0) return false;

        var target = new ExceptionTarget(
            metric,
            Path: NormalizePath(filePath),
            Symbol: symbol,
            Id: metric);

        // Called from the parallel per-method pass (ThreadState.EvalGate) as well as the single-threaded
        // type/severity passes, so mutation of the used set + counter is guarded.
        lock (_gate)
        {
            var hit = _live.FirstOrDefault(e => DependablyExceptions.Matches(e, target));
            if (hit is null) return false;

            _used.Add(hit);
            Suppressed++;
            return true;
        }
    }

    /// <summary>
    /// The stderr notices for this run: a suppressed-count line, then one line per unused (live but
    /// never-matched) and per expired exception (spec §6.3–6.5). Empty when nothing is noteworthy.
    /// </summary>
    public IReadOnlyList<string> Notices()
    {
        var notices = new List<string>();
        if (Suppressed > 0)
        {
            notices.Add($"{Suppressed} metric violation(s) suppressed by .dependably exceptions");
        }

        foreach (var ex in _live.Where(e => !_used.Contains(e)))
        {
            notices.Add($"unused exception for rule \"{ex.Rule}\" — {ex.Reason}");
        }

        foreach (var ex in _expired)
        {
            notices.Add($"exception expired {ex.Expires:yyyy-MM-dd} for rule \"{ex.Rule}\" — {ex.Reason}");
        }

        return notices;
    }

    private static string? NormalizePath(string? path)
        => string.IsNullOrEmpty(path) ? null : path.Replace('\\', '/');
}
