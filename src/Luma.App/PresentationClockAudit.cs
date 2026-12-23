using System.Diagnostics;
using System.Text.Json;
using Luma.Infrastructure;

namespace Luma.App;

internal static class PresentationClockAudit
{
    internal static async Task RunAsync(MpvPlayerController player, string report, object runtime, CancellationToken token = default)
    {
        var samples = new List<object>();
        var failures = new List<string>();
        var stopwatch = Stopwatch.StartNew();
        (double Pts, double Audio, bool Paused, long Drops) Sample(string phase)
        {
            token.ThrowIfCancellationRequested();
            var start = stopwatch.Elapsed.TotalMilliseconds;
            var clock = player.ReadPresentationClock();
            var pts = clock.Position;
            var audio = clock.Audio;
            samples.Add(new { phase, start, elapsed = stopwatch.Elapsed.TotalMilliseconds - start,
                pts, audio, delta = pts - audio, offset = clock.AVSync, state = clock.Paused ? "Paused" : "Playing", clock.Speed,
                generation = player.PlaybackRestarts, generated = player.VfgGeneratedFrames,
                seeking = player.IsSeeking, drops = clock.Drops });
            return (pts, audio, clock.Paused, clock.Drops);
        }

        async Task CheckPlaying(string phase)
        {
            await Task.Delay(1800, token);
            var differences = new List<double>();
            var first = 0d;
            for (var i = 0; i < 18; i++)
            {
                var (pts, audio, paused, drops) = Sample(phase);
                if (drops < 0) failures.Add(phase + " drop counter unavailable");
                if (i == 0) first = pts;
                if (audio < 0 || pts <= 0 || paused) failures.Add(phase + " missing audio/video clock");
                if (i == 17 && pts - first < 1) failures.Add(phase + " stalled playback");
                differences.Add(Math.Abs(pts - audio));
                await Task.Delay(88, token);
            }
            differences.Sort();
            if (differences[differences.Count/2] > .055 || differences[^2] > .09)
                failures.Add(phase + " audio/video timestamp drift");
            if (!player.MotionInterpolationActive || !string.IsNullOrEmpty(player.MotionInterpolationFailure))
                failures.Add(phase + " High 3x unavailable");
        }

        async Task WaitSeek(long prior)
        {
            var wait = Stopwatch.StartNew();
            while ((player.PlaybackRestarts == prior || player.IsSeeking) && wait.Elapsed.TotalSeconds < 6)
                await Task.Delay(15, token);
            if (player.PlaybackRestarts == prior || player.IsSeeking) failures.Add("Seek did not complete");
        }

        await CheckPlaying("start");
        await player.PauseAsync();
        await Task.Delay(110, token);
        var paused = Sample("paused");
        await Task.Delay(500, token);
        var frozen = Sample("frozen");
        if (Math.Abs(frozen.Pts - paused.Pts) > .001 || !frozen.Paused || !paused.Paused)
            failures.Add("Paused video advanced");
        foreach (var backwards in new[] { false, false, true, false })
        {
            var prior = player.PlaybackRestarts;
            await player.FrameStepAsync(backwards);
            await WaitSeek(prior);
            var next = Sample(backwards ? "step-back" : "single-step");
            var delta = (next.Pts - paused.Pts) * (backwards ? -1 : 1);
            if (delta <= .002 || delta > .052 || !next.Paused)
                failures.Add("Incorrect " + (backwards ? "backward" : "forward") + " step");
            paused = next;
        }
        await player.PlayAsync();
        await CheckPlaying("resume");
        await player.PauseAsync();
        foreach (var position in new[] { 37.5, 140d, 88.25 })
        {
            var prior = player.PlaybackRestarts;
            await player.SeekAsync(TimeSpan.FromSeconds(position));
            await WaitSeek(prior);
            var actual = Sample("seek-paused");
            if (Math.Abs(actual.Pts - position) > .10 || !actual.Paused)
                failures.Add("Stale paused seek at " + position);
        }
        await player.PlayAsync();
        await CheckPlaying("after-seek");
        var before = Sample("before-fast");
        var timer = Stopwatch.StartNew();
        await player.SetSpeedAsync(2);
        await Task.Delay(950, token);
        var fast = Sample("fast");
        var fastRate = (fast.Pts - before.Pts) / timer.Elapsed.TotalSeconds;
        if (fastRate < 1.65 || fastRate > 2.35 || Math.Abs(fast.Pts - fast.Audio) > .12 || player.MotionInterpolationActive)
            failures.Add("Fast playback rate, sync or interpolation state incorrect");
        await player.SetSpeedAsync(1);
        await Task.Delay(460, token);
        var restored = Sample("restored");
        if (restored.Pts - fast.Pts < .25 || Math.Abs(restored.Pts - restored.Audio) > .12)
            failures.Add("Playback stalled on returning to normal speed");
        if (before.Drops < 0 || fast.Drops != before.Drops || restored.Drops != before.Drops)
            failures.Add($"Dropped frames across speed change ({before.Drops}, {fast.Drops}, {restored.Drops})");
        var generatedBefore = player.VfgGeneratedFrames;
        await CheckPlaying("normal");
        var final = Sample("final");
        if (final.Drops != restored.Drops || player.VfgGeneratedFrames <= generatedBefore)
            failures.Add("Lost frames or no new interpolated frames after restoring normal speed");
        var result = new { passed = failures.Count == 0, failures, samples, runtime };
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented=true }), token);
    }
}
