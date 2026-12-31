using System.Security.Cryptography;
using System.Threading.Channels;
using TrueRng.Core.Device;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;

namespace TrueRng.Web;

public enum JobState { Waiting, Running, Done, Failed, Cancelled }

/// <summary>How long things are kept. Tests shorten these.</summary>
public sealed record JobTimes(TimeSpan Unwatched, TimeSpan ResultKept, TimeSpan FileKept)
{
    public static readonly JobTimes Default = new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1));
}

/// <summary>Finished output: in memory, or for white noise a temporary file.</summary>
public sealed record JobResult(string ContentType, string? FileName, byte[]? Bytes = null, string? Path = null)
{
    public void Destroy()
    {
        if (Bytes is not null) CryptographicOperations.ZeroMemory(Bytes);
        if (Path is not null) try { File.Delete(Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed class Job(string title, bool keepsRunning, Func<NoiseSession, IProgress<double>, CancellationToken, JobResult> work) : IProgress<double>
{
    internal readonly CancellationTokenSource Cancel = new();
    internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal long LastSeen = Environment.TickCount64, FinishedAt;
    internal bool Taken;

    // Shown in web addresses, so it must be impossible to guess. It never comes from the stick's output.
    public string Id { get; } = RandomNumberGenerator.GetHexString(32, lowercase: true);
    public string Title => title;
    /// <summary>Goes on if the page is closed. Only for work that can take hours.</summary>
    internal bool KeepsRunning => keepsRunning;
    internal Func<NoiseSession, IProgress<double>, CancellationToken, JobResult> Work => work;
    public JobState State { get; internal set; }
    public double Progress { get; private set; }
    public string? Error { get; internal set; }
    public JobResult? Result { get; internal set; }
    void IProgress<double>.Report(double value) => Progress = value;
}

public sealed class BusyException(string message) : Exception(message);

/// <summary>Runs jobs in order, one at a time, and forgets their results soon after.</summary>
public sealed class JobQueue : IAsyncDisposable
{
    public const int MaxWaiting = 10, MaxFinished = 20, MaxFiles = 3;
    private readonly ISessionHost _host;
    private readonly JobTimes _times;
    private readonly Channel<Job> _queue = Channel.CreateUnbounded<Job>();
    private readonly Dictionary<string, Job> _jobs = [];
    private readonly Timer _sweep;
    private readonly Task _worker;

    public JobQueue(ISessionHost host, JobTimes times)
    {
        (_host, _times) = (host, times);
        _worker = Task.Run(Work);
        var every = TimeSpan.FromMilliseconds(Math.Clamp(times.Unwatched.TotalMilliseconds / 4, 20, 5000));
        _sweep = new Timer(_ => Sweep(), null, every, every);
    }

    public (Job? Running, int Waiting) Load()
    {
        lock (_jobs) return (_jobs.Values.FirstOrDefault(j => j.State == JobState.Running), _jobs.Values.Count(j => j.State == JobState.Waiting));
    }

    public Job Add(Job job)
    {
        lock (_jobs)
        {
            if (_jobs.Values.Count(j => j.State == JobState.Waiting) >= MaxWaiting) throw new BusyException("Too many jobs are waiting. Try again in a moment.");
            if (job.KeepsRunning && _jobs.Values.Count(j => j.KeepsRunning) >= MaxFiles)
                throw new BusyException($"{MaxFiles} audio files are already being made or waiting to be downloaded. Download or cancel one first.");
            _jobs.Add(job.Id, job);
        }
        _queue.Writer.TryWrite(job);
        return job;
    }

    public Job? Find(string id)
    {
        lock (_jobs)
        {
            if (!_jobs.TryGetValue(id, out var job)) return null;
            job.LastSeen = Environment.TickCount64;
            return job;
        }
    }

    /// <summary>Claims the result for sending, so it goes out once. Follow with Remove, or GiveBack if sending failed.</summary>
    public JobResult? Take(Job job)
    {
        lock (_jobs)
        {
            if (job.Taken || job.State != JobState.Done || !_jobs.ContainsKey(job.Id)) return null;
            job.Taken = true;
            return job.Result;
        }
    }

    public void GiveBack(Job job) { lock (_jobs) { job.Taken = false; job.LastSeen = Environment.TickCount64; } }

    /// <summary>Cancels the job if it hasn't finished, and forgets it and its result.</summary>
    public void Remove(Job job)
    {
        lock (_jobs) _jobs.Remove(job.Id);
        job.Cancel.Cancel();
        if (job.Finished.Task.IsCompleted) job.Result?.Destroy();
    }

    /// <summary>Stops the running job but keeps it, so its owner sees what happened.</summary>
    public void StopRunning() => Load().Running?.Cancel.Cancel();

    private async Task Work()
    {
        await foreach (var job in _queue.Reader.ReadAllAsync())
        {
            JobResult? result = null;
            var state = JobState.Cancelled;
            try
            {
                job.Cancel.Token.ThrowIfCancellationRequested();
                result = await _host.Run((session, ct) =>
                {
                    lock (_jobs) job.State = JobState.Running;
                    return job.Work(session, job, ct);
                }, job.Cancel.Token);
                state = JobState.Done;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is NoiseException or SettingException or IOException or UnauthorizedAccessException) { (state, job.Error) = (JobState.Failed, e.Message); }
            catch (Exception e) { (state, job.Error) = (JobState.Failed, $"Something went wrong ({e.GetType().Name})."); }
            lock (_jobs)
            {
                (job.Result, job.State, job.FinishedAt) = (result, state, Environment.TickCount64);
                job.LastSeen = job.FinishedAt;
                job.Finished.TrySetResult();
                if (!_jobs.ContainsKey(job.Id)) result?.Destroy();
            }
        }
    }

    private void Sweep()
    {
        List<Job> old;
        lock (_jobs)
        {
            long now = Environment.TickCount64;
            bool Expired(Job j) => j.Finished.Task.IsCompleted
                ? !j.Taken && now - j.FinishedAt > (j.Result?.Path is null ? _times.ResultKept : _times.FileKept).TotalMilliseconds
                : !j.KeepsRunning && now - j.LastSeen > _times.Unwatched.TotalMilliseconds;
            old = [.. _jobs.Values.Where(Expired)];
            old.AddRange(_jobs.Values.Except(old).Where(j => j is { Taken: false, KeepsRunning: false } && j.Finished.Task.IsCompleted)
                .OrderByDescending(j => j.FinishedAt).Skip(MaxFinished));
        }
        foreach (var job in old) Remove(job);
    }

    public async ValueTask DisposeAsync()
    {
        await _sweep.DisposeAsync();
        _queue.Writer.TryComplete();
        List<Job> all;
        lock (_jobs) all = [.. _jobs.Values];
        foreach (var job in all) Remove(job);
        await _worker;
    }
}
