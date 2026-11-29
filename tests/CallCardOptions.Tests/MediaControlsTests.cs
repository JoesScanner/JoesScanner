using JoesScanner.Services;

internal static class MediaControlsTests
{
    internal static async Task RunAsync()
    {
        var completion = new PlaybackCompletion();
        var bookmark = new MobilePausePosition();
        using var subscription = completion.Pause.Observe(bookmark.OnPauseChanged);
        using (var original = new MobileRecordingAttempt(completion))
        {
            original.Start();
            bookmark.Observe(6.1);
            completion.Pause.Set(true);
            if (!original.Interrupt() || original.Confirm(default))
                throw new Exception("Interrupted paused player advanced the recording.");
        }
        var resume = completion.Pause.WaitAsync(default);
        bookmark.Observe(0);
        if (resume.IsCompleted || bookmark.ResumeSeconds != 6.1)
            throw new Exception("Recreation lost the position or resumed a deliberately paused clip.");
        using (var canceled = new CancellationTokenSource())
        {
            var waiting = completion.Pause.WaitAsync(canceled.Token);
            canceled.Cancel();
            try { await waiting; throw new Exception("Retired player survived cancellation."); }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        }

        completion.Pause.Set(false);
        await resume.WaitAsync(TimeSpan.FromSeconds(1));
        if (bookmark.ResumeSeconds != 6.1) throw new Exception("Explicit Play lost the pending seek.");
        using (var expired = new CancellationTokenSource())
        {
            var checks = 0;
            completion.ValidateGrant = () => { checks++; expired.Cancel(); };
            try { completion.ValidateAccess(expired.Token); throw new Exception("Expired grant allowed native resume."); }
            catch (OperationCanceledException) when (expired.IsCancellationRequested) { }
            try { completion.ValidateAccess(expired.Token); } catch (OperationCanceledException) { }
            if (checks != 1) throw new Exception("Retired player re-entered authorization.");
        }

        bookmark.Started();
        if (bookmark.ResumeSeconds.HasValue) throw new Exception("An ordinary interruption inherited an old bookmark.");
        Console.WriteLine("PASS Mobile paused position, interruption, recreation, cancellation and grant expiry");

        foreach (var replaced in new[] { false, true })
        {
            var retired = new CleanupProbe();
            var replacement = new CleanupProbe();
            CleanupProbe? slot = replaced ? replacement : retired;
            try { NativePlayerCleanup.Release(ref slot, retired, () => throw new IOException("Teardown")); }
            catch (IOException) { }
            if (!retired.Disposed || slot != (replaced ? replacement : null) || replacement.Disposed)
                throw new Exception("Failed native teardown leaked a player or retired its replacement.");
        }
        Console.WriteLine("PASS Native teardown failure disposes only the retiring player");
    }

    private sealed class CleanupProbe : IDisposable
    {
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
}
