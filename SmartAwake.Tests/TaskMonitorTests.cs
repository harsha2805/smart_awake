using System.Diagnostics;
using SmartAwake;

internal static class TaskMonitorTests
{
    public static void Run()
    {
        var tasks = ProcessActivityMonitor.GetRunningTasks().ToList();
        var groups = tasks.Where(t => t.IsGroup).ToList();

        Console.WriteLine($"Apps ({groups.Count(g => g.IsApp)})");
        foreach (var group in groups.Where(g => g.IsApp))
        {
            Console.WriteLine($"  {group.RowTitle} {group.RowCount}  {group.RowDetail}  [{group.ProcessName}{(group.IconPixels is null ? ", no icon" : "")}]");
        }
        Console.WriteLine($"Background processes ({groups.Count(g => g.Category == RunningTaskInfo.BackgroundCategory)})");
        foreach (var group in groups.Where(g => g.Category == RunningTaskInfo.BackgroundCategory).Take(25))
        {
            Console.WriteLine($"  {group.RowTitle} {group.RowCount}  {group.RowDetail}  [{group.ProcessName}]");
        }
        Console.WriteLine($"{RunningTaskInfo.WindowsCategory} ({groups.Count(g => g.Category == RunningTaskInfo.WindowsCategory)})");
        foreach (var group in groups.Where(g => g.Category == RunningTaskInfo.WindowsCategory))
        {
            Console.WriteLine($"  {group.RowTitle} {group.RowCount}  {group.RowDetail}");
        }
        Console.WriteLine();

        Check(groups.Count > 0, "Lists running tasks");
        Check(tasks.Select(t => t.Key).Distinct().Count() == tasks.Count, "Every row has a distinct key");
        Check(tasks.Select(t => t.Category).Distinct().SequenceEqual(new[] { RunningTaskInfo.AppsCategory, RunningTaskInfo.BackgroundCategory, RunningTaskInfo.WindowsCategory }.Where(c => tasks.Any(t => t.Category == c))),
            "Apps, then background processes, then Windows processes");
        Check(groups.All(g => g.Children.Count == 0 || g.Children.Count == g.ProcessCount), "A group of several processes has a row per process");
        Check(tasks.All(t => t.IsGroup || tasks.IndexOf(t) > tasks.IndexOf(t.Parent!)), "Process rows follow their group");
        Check(!tasks.Any(t => t.ProcessIds.Contains(Environment.ProcessId)), "Smart Awake's own process isn't listed");

        if (groups.FirstOrDefault(g => g.ProcessName.Equals("Code", StringComparison.OrdinalIgnoreCase)) is { } code)
        {
            Check(code.Name == "Visual Studio Code" && code.Matches(["vis"]), "VS Code shows and searches as \"Visual Studio Code\"");
        }

        var search = groups.First(g => g.ProcessCount > 1 && g.HasChildren);
        Check(search.Matches([search.Children[^1].ProcessIds[0].ToString()]), "A group matches a search for one of its PIDs");
        Check(search.Children[^1].MatchesPid([search.Children[^1].ProcessIds[0].ToString()]), "That PID's process row is revealed by the search");

        // Watching one process: done when it exits.
        using (var single = StartPing(3))
        {
            var row = ProcessActivityMonitor.GetRunningTasks().First(t => t.ProcessIds.Contains(single.Id) && (t.ProcessCount == 1 || t.IsChild));
            var result = Watch(row, TimeSpan.FromSeconds(20));
            Check(result?.Reason == TaskCompletionReason.Exited, "A single watched process completes when it exits");
        }

        // Watching a group: not done until its last process exits.
        using (var shortPing = StartPing(2))
        using (var longPing = StartPing(9))
        {
            var group = ProcessActivityMonitor.GetRunningTasks().First(t => t.IsGroup && t.ProcessIds.Contains(shortPing.Id));
            Check(group.ProcessIds.Contains(longPing.Id), "Both processes of one executable form one group");
            var started = Stopwatch.StartNew();
            var result = Watch(group, TimeSpan.FromSeconds(30));
            Check(result?.Reason == TaskCompletionReason.Exited && longPing.HasExited && started.Elapsed > TimeSpan.FromSeconds(5),
                $"A watched group completes only after its last process exits ({started.Elapsed.TotalSeconds:0.0}s)");
        }

        // Events are matched to their watch, so a late one can't end the next session.
        using (var ping = StartPing(1))
        using (var other = StartPing(30))
        using (var monitor = new ProcessActivityMonitor())
        using (var done = new ManualResetEventSlim())
        {
            RunningTaskInfo Row(Process p) => ProcessActivityMonitor.GetRunningTasks().First(t => t.ProcessIds.Contains(p.Id) && (t.ProcessCount == 1 || t.IsChild));
            TaskMonitorCompletion? late = null;
            var first = Row(ping);
            var second = Row(other);
            monitor.Completed += (_, e) => { late = e; done.Set(); };
            monitor.Start(first, 0.1, TimeSpan.FromHours(1));
            var firstId = monitor.CurrentWatchId;
            done.Wait(TimeSpan.FromSeconds(20));
            Check(late?.WatchId == firstId, "A completion carries its own watch's id");
            monitor.Stop();
            Check(late?.WatchId != monitor.CurrentWatchId, "Stopping makes an already raised completion stale");
            monitor.Start(second, 0.1, TimeSpan.FromHours(1));
            Check(late?.WatchId != monitor.CurrentWatchId, "It stays stale once another watch starts");
            other.Kill();
        }

        Console.WriteLine(_failures == 0 ? "All task monitor checks passed." : $"{_failures} task monitor check(s) FAILED.");
        if (_failures > 0) Environment.ExitCode = 1;
    }

    private static int _failures;

    private static Process StartPing(int seconds) => Process.Start(new ProcessStartInfo("ping.exe", $"-n {seconds + 1} 127.0.0.1")
    {
        CreateNoWindow = true,
        UseShellExecute = false,
        RedirectStandardOutput = true
    })!;

    private static TaskMonitorCompletion? Watch(RunningTaskInfo task, TimeSpan timeout)
    {
        using var monitor = new ProcessActivityMonitor();
        using var done = new ManualResetEventSlim();
        TaskMonitorCompletion? completion = null;
        monitor.Completed += (_, e) => { completion = e; done.Set(); };
        // A high idle window so only an exit can finish it.
        monitor.Start(task, cpuIdleThresholdPercent: 0.1, idleDuration: TimeSpan.FromHours(1));
        done.Wait(timeout);
        return completion;
    }

    private static void Check(bool condition, string name)
    {
        Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {name}");
        if (!condition) _failures++;
    }
}
