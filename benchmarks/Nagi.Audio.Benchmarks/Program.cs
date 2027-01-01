using System.Diagnostics;
using System.Text.Json;
using Nagi.Audio.Benchmarks;
using Nagi.Audio.Mpv;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Windows.Win32;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

const float threshold = 0.000002f;
var scenario = args[0];
var directory = args[1];
using var host = new PlayerHost();
var player = host.Player;
var timeout = TimeSpan.FromSeconds(8);

Song Track(string name) => new() { FilePath = Path.Combine(directory, name) };
static void Report(object result) => Console.WriteLine(JsonSerializer.Serialize(result));
static double ClockMs() => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

try
{
    switch (scenario)
    {
        case "gap":
        case "repeat":
            await GapAsync(args[2], args[3], repeat: scenario == "repeat");
            break;
        case "pcm":
            RenderPcm(args[2], args[3]);
            Report(new { outcome = "eof" });
            break;
        case "latency":
            await LatencyAsync();
            break;
        case "previous":
            await PreviousAsync();
            break;
        case "steady":
            await SteadyAsync(args[2]);
            break;
        case "tone":
            await ToneAsync(args[2], args[3]);
            break;
        case "controls":
            await ControlsAsync();
            break;
        case "live":
            await LiveAsync();
            break;
        case "mixer":
            await MixerAsync();
            break;
        case "normalize":
            var measurement = await new MpvLoudnessAnalyzer().AnalyzeAsync(Track(args[2]).FilePath)
                ?? throw new InvalidDataException("Missing loudness measurement.");
            Report(new { loudnessLufs = measurement.LoudnessLufs, peak = measurement.Peak });
            break;
        default:
            throw new ArgumentException("Unknown scenario.");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}

async Task<double> FirstProgressAsync(double targetSeconds, double beforeSeconds = double.PositiveInfinity)
{
    var progress = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
    void OnPosition()
    {
        var seconds = player.CurrentPosition.TotalSeconds;
        if (seconds >= targetSeconds && seconds < beforeSeconds) progress.TrySetResult(ClockMs());
    }

    void Failed() => progress.TrySetException(new InvalidOperationException("Playback stopped before the target."));
    player.PositionChanged += OnPosition;
    player.ErrorOccurred += Failed;
    player.PlaybackEnded += Failed;
    try { return await progress.Task.WaitAsync(timeout); }
    finally
    {
        player.PositionChanged -= OnPosition;
        player.ErrorOccurred -= Failed;
        player.PlaybackEnded -= Failed;
    }
}

async Task LatencyAsync()
{
    var song = Track("one.flac");
    var seekSong = Track("seek.flac");
    using var audio = new ProcessAudio();
    var init = ClockMs();
    await player.SetVolumeAsync(1);
    await player.SetMuteAsync(false);
    await player.ApplyEqualizerSettingsAsync(new EqualizerSettings { BandGains = new float[10].ToList() });
    var initMs = ClockMs() - init;
    var progress = FirstProgressAsync(0.05);
    var start = ClockMs();
    await player.LoadAsync(song);
    await player.PlayAsync();
    var progressMs = await progress - start;
    await Task.Delay(180);
    var stopping = ClockMs();
    await player.StopAsync();
    var stopMs = ClockMs() - stopping;
    using var exclusiveRead = File.OpenHandle(song.FilePath, share: FileShare.None);
    await Task.Delay(150);
    progress = FirstProgressAsync(0.1);
    await player.LoadAsync(seekSong);
    await player.PlayAsync();
    await progress;
    await Task.Delay(150);
    progress = FirstProgressAsync(4);
    var seeking = ClockMs();
    await player.SeekAsync(TimeSpan.FromSeconds(4));
    var seekProgressMs = await progress - seeking;
    await Task.Delay(300);
    await player.StopAsync();
    var samples = audio.Finish();
    var first = samples.FindIndex(IsSignal);
    var afterSeek = samples.FindIndex(audio.IndexAt(seeking), IsSignal);
    if (first < 0 || audio.TimeMs(first) >= stopping || afterSeek < 0)
        throw new InvalidOperationException("Missing startup or seek signal.");
    Report(new { initMs, startMs = audio.TimeMs(first) - start, progressMs, seekMs = audio.TimeMs(afterSeek) - seeking, seekProgressMs, stopMs });
}

async Task PreviousAsync()
{
    var song = Track("previous.flac");
    using var audio = new ProcessAudio();
    await using var queue = host.QueueFor(song);
    await queue.InitializeAsync(false);
    var progress = FirstProgressAsync(0.1);
    await queue.PlayAsync([song.Id]);
    await progress;
    progress = FirstProgressAsync(4.2);
    await queue.SeekAsync(TimeSpan.FromSeconds(4));
    await progress;
    await Task.Delay(250);
    progress = FirstProgressAsync(0, beforeSeconds: 2);
    var pressed = ClockMs();
    await queue.PreviousAsync();
    var progressMs = await progress - pressed;
    await Task.Delay(300);
    var samples = audio.Finish();
    var first = samples.FindIndex(audio.IndexAt(pressed - 100), IsSignal);
    if (first < 0 || audio.TimeMs(first) < pressed || queue.CurrentTrack?.Id != song.Id)
        throw new InvalidOperationException("Expected Previous to restart the tone from silence.");
    Report(new { soundMs = audio.TimeMs(first) - pressed, progressMs });
}

async Task SteadyAsync(string file)
{
    using var process = Process.GetCurrentProcess();
    var progress = FirstProgressAsync(1);
    await player.SetVolumeAsync(1);
    await player.LoadAsync(Track(file));
    await player.PlayAsync();
    await progress;
    var notifications = 0;
    player.PositionChanged += () => Interlocked.Increment(ref notifications);
    var cpu = process.TotalProcessorTime;
    var start = ClockMs();
    await Task.Delay(10000);
    process.Refresh();
    var elapsed = ClockMs() - start;
    var cost = (process.TotalProcessorTime - cpu).TotalMilliseconds;
    if (!player.IsPlaying || player.CurrentPosition.TotalSeconds < 10) throw new InvalidOperationException("Playback stalled.");
    Report(new
    {
        cpuMs = cost,
        elapsedMs = elapsed,
        corePercent = 100 * cost / elapsed,
        workingSetMiB = process.WorkingSet64 / 1048576d,
        privateMiB = process.PrivateMemorySize64 / 1048576d,
        threads = process.Threads.Count,
        updatesPerSecond = notifications * 1000 / elapsed
    });
    await player.StopAsync();
}

async Task ToneAsync(string name, string mode)
{
    var end = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    player.PlaybackEnded += () => end.TrySetResult("eof");
    player.ErrorOccurred += () => end.TrySetResult("error");
    var duration = 0d;
    player.DurationChanged += () => duration = Math.Max(duration, player.Duration.TotalSeconds);
    await player.SetVolumeAsync(mode == "half" ? 0.5 : 1);
    await player.SetMuteAsync(mode == "mute");
    var gains = new float[10];
    if (mode == "eq") gains[5] = 6;
    if (mode == "adjacent") gains[4] = 6;
    if (mode == "treble") gains[9] = 6;
    if (mode == "fade") host.Settings.Set(PlaybackSettings.FadeOnPlayPause, true);
    var equalizer = new EqualizerSettings { BandGains = [.. gains] };
    if (mode == "preamp") equalizer.PreampDb = -6;
    await player.ApplyEqualizerSettingsAsync(equalizer);
    await player.SetReplayGainAsync(mode switch { "gain" => -6, "quiet" => 14, _ => 0 });
    if (mode == "speed") await player.SetPlaybackRateAsync(1.5);
    var stream = mode == "http" ? new Uri(args[4]) : null;
    if (stream != null && !stream.IsLoopback) throw new ArgumentException("Expected the loopback fixture server.");
    using var audio = new ProcessAudio();
    var start = ClockMs();
    await player.LoadAsync(Track(name), stream);
    if (mode == "preseek") await player.SeekAsync(TimeSpan.FromSeconds(4.125));
    var accepted = await player.PlayAsync();
    var outcome = await end.Task.WaitAsync(timeout);
    var elapsed = ClockMs() - start;
    await Task.Delay(150);
    var samples = audio.Finish();
    var first = samples.FindIndex(IsSignal);
    var last = samples.FindLastIndex(IsSignal);
    var center = (first + last) / 2;
    var rms = 0d;
    var attackRms = 0d;
    var hz = 0;
    if (last - first > ProcessAudio.SampleRate / 2 + 1)
    {
        rms = Rms(samples, center - ProcessAudio.SampleRate / 4, 500);
        attackRms = Rms(samples, first, 50);
        hz = Frequency(samples, center);
    }

    Report(new
    {
        outcome,
        duration,
        accepted = accepted?.TotalSeconds,
        elapsed,
        rms,
        attackRms,
        hz,
        peak = samples.Max(Math.Abs),
        startMs = first < 0 ? (double?)null : audio.TimeMs(first) - start,
        signalMs = first < 0 ? 0 : audio.TimeMs(last) - audio.TimeMs(first)
    });
}

async Task GapAsync(string firstFile, string secondFile, bool repeat)
{
    var first = Track(firstFile);
    var second = Track(secondFile);
    first.Duration = second.Duration = TimeSpan.FromSeconds(3);
    first.ReplayGainTrackGain = 0;
    second.ReplayGainTrackGain = -6;
    host.Settings.Set(PlaybackSettings.VolumeNormalization, true);
    using var audio = new ProcessAudio();
    await using var queue = host.QueueFor(first, second);
    await queue.InitializeAsync(false);
    if (repeat) await queue.SetRepeatModeAsync(RepeatMode.RepeatOne);
    var replay = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var played = new List<Guid>();
    double? changed = null;
    queue.TrackChanged += () =>
    {
        if (queue.CurrentTrack is { } track)
        {
            played.Add(track.Id);
            if (repeat && played.Count == 2) replay.TrySetResult(ClockMs());
            if (track.Id == second.Id) changed = ClockMs();
        }
        else done.TrySetResult();
    };
    await queue.PlayAsync([first.Id, second.Id]);
    double? replayAt = null;
    if (repeat)
    {
        replayAt = await replay.Task.WaitAsync(timeout);
        await FirstProgressAsync(1, beforeSeconds: 2);
        await queue.SetRepeatModeAsync(RepeatMode.Off);
    }

    await done.Task.WaitAsync(timeout);
    Guid[] expected = repeat ? [first.Id, first.Id, second.Id] : [first.Id, second.Id];
    if (!played.SequenceEqual(expected)) throw new InvalidOperationException("Unexpected queue order.");

    await Task.Delay(150);
    var samples = audio.Finish();
    var start = samples.FindIndex(IsSignal);
    var finish = samples.FindLastIndex(IsSignal);
    if (start < 0 || finish - start < ProcessAudio.SampleRate * (repeat ? 8.5 : 5.5) ||
        Math.Abs(Frequency(samples, start + ProcessAudio.SampleRate) - 1000) > 3 ||
        (repeat && Math.Abs(Frequency(samples, start + ProcessAudio.SampleRate * 4) - 1000) > 3) ||
        Math.Abs(Frequency(samples, finish - ProcessAudio.SampleRate) - 500) > 3)
        throw new InvalidOperationException("Missing or out-of-order test tones.");
    var replayMs = replayAt - audio.TimeMs(start);
    var replayGapMs = repeat ? audio.LongestGapMs(start + ProcessAudio.SampleRate * 3, threshold) : (double?)null;
    var center = finish - ProcessAudio.SampleRate * 3;
    var gapMs = audio.LongestGapMs(center, threshold);
    var spanMs = audio.TimeMs(finish) - audio.TimeMs(start);
    double? trackChangedMs = null;
    double? beforeRatio = null;
    double? afterRatio = null;
    if (gapMs < 1)
    {
        var crossings = Enumerable.Range(center - ProcessAudio.SampleRate, 2 * ProcessAudio.SampleRate)
            .Where(i => samples[i] > 0 && samples[i - 1] <= 0).ToArray();
        const int midpointPeriod = ProcessAudio.SampleRate * 3 / 2000;
        var boundary = crossings.Zip(crossings.Skip(1)).First(pair => pair.Second - pair.First > midpointPeriod).First;
        trackChangedMs = changed - audio.TimeMs(boundary);
        var reference = Rms(samples, boundary - ProcessAudio.SampleRate, 200);
        beforeRatio = Rms(samples, boundary - ProcessAudio.SampleRate / 50, 20) / reference;
        afterRatio = Rms(samples, boundary, 20) / reference;
    }

    Report(new { gapMs, spanMs, trackChangedMs, beforeRatio, afterRatio, replayMs, replayGapMs });
}

void RenderPcm(string firstFile, string secondFile)
{
    using var mpv = new MpvClient();
    mpv.Initialize(host.GetAppName(), exclusive: false);
    mpv.Set("ao", "pcm");
    mpv.Set("ao-pcm-file", Path.Combine(directory, "joined.wav"));
    mpv.Set("gapless-audio", "weak");
    mpv.Set("pause", "yes");
    var first = mpv.LoadFile(Track(firstFile).FilePath);
    var last = mpv.LoadFile(Track(secondFile).FilePath, "append");
    mpv.Set("pause", "no");
    var until = ClockMs() + timeout.TotalMilliseconds;
    var firstEnded = false;
    while (ClockMs() < until)
    {
        var message = mpv.Wait(0.5);
        if (message.Kind != MpvClient.Event.EndFile) continue;
        if (message.Reason != MpvClient.EndReason.Eof) throw new InvalidOperationException(message.ToString());
        if (message.EntryId == first) firstEnded = true;
        if (message.EntryId == last && firstEnded) return;
    }

    throw new TimeoutException("The native queue did not play both tracks.");
}

async Task ControlsAsync()
{
    var devices = await player.GetAudioOutputDevicesAsync();
    var invalid = await player.SetAudioOutputDeviceAsync("missing-device");
    var selected = devices.Count != 0 && await player.SetAudioOutputDeviceAsync(devices[0].Id);
    var reset = await player.SetAudioOutputDeviceAsync("");
    var ends = 0;
    var errors = 0;
    player.PlaybackEnded += () => Interlocked.Increment(ref ends);
    player.ErrorOccurred += () => Interlocked.Increment(ref errors);
    var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    player.ErrorOccurred += () => failure.TrySetResult();
    await player.LoadAsync(Track("missing.flac"));
    await player.PlayAsync();
    await failure.Task.WaitAsync(TimeSpan.FromSeconds(4));
    await player.StopAsync();

    var song = Track("seek.flac");
    await player.LoadAsync(song);
    await player.SeekAsync(TimeSpan.FromSeconds(1.125));
    var started = FirstProgressAsync(1.2);
    var accepted = await player.PlayAsync();
    await started;
    await player.PauseAsync();
    await Task.Delay(200);
    await player.SeekAsync(TimeSpan.FromSeconds(4.125));
    await Task.Delay(300);
    var paused = !player.IsPlaying && Math.Abs(player.CurrentPosition.TotalSeconds - 4.125) < 0.025;
    var resumed = FirstProgressAsync(4.3);
    var resumeAt = await player.PlayAsync();
    await resumed;
    host.Settings.Set(PlaybackSettings.FadeOnPlayPause, true);
    await player.PauseAsync();
    await Task.Delay(40);
    await player.PlayAsync();
    await Task.Delay(450);
    var cancelledFade = player.IsPlaying;
    await player.PauseAsync();
    await Task.Delay(400);
    var faded = !player.IsPlaying;
    await player.StopAsync();

    host.Settings.Set(PlaybackSettings.FadeOnPlayPause, false);
    for (var i = 0; i < 20; i++)
    {
        await player.LoadAsync(Track(i % 2 == 0 ? "one.flac" : "two.flac"));
        await player.PlayAsync();
    }

    await player.LoadAsync(song);
    var final = FirstProgressAsync(0.25);
    await player.PlayAsync();
    await final;
    await player.StopAsync();
    await Task.Delay(250);
    Report(new
    {
        devices = devices.Count,
        invalid,
        selected,
        reset,
        accepted = accepted?.TotalSeconds,
        paused,
        resume = resumeAt == null,
        cancelledFade,
        faded,
        ends,
        errors,
        stopped = !player.IsPlaying && !player.IsOpening
    });
}

async Task MixerAsync()
{
    await player.SetVolumeAsync(0.5);
    await player.SetMuteAsync(false);
    var ready = FirstProgressAsync(0.25);
    await player.LoadAsync(Track("seek.flac"));
    await player.PlayAsync();
    await ready;

    var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
    devices.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var output);
    output.Activate(typeof(IAudioSessionManager).GUID, CLSCTX.CLSCTX_ALL, null, out var manager);
    ((IAudioSessionManager)manager).GetSimpleAudioVolume(Guid.Empty, 0, out var session);
    session.GetMasterVolume(out var initial);
    session.SetMasterVolume(0.35f, Guid.Empty);
    session.SetMute(true, Guid.Empty);
    await Task.Delay(600);
    var reported = player.Volume;
    var muted = player.IsMuted;
    await player.LoadAsync(Track("two.flac"));
    ready = FirstProgressAsync(0.25);
    await player.PlayAsync();
    await ready;
    session.GetMasterVolume(out var after);
    session.GetMute(out var afterMute);
    await player.SetMuteAsync(false);
    session.SetMasterVolume(0.2f, Guid.Empty);
    session.SetMute(true, Guid.Empty);
    await player.LoadAsync(Track("seek.flac"));
    ready = FirstProgressAsync(0.25);
    await player.PlayAsync();
    await ready;
    session.GetMasterVolume(out var replaced);
    session.GetMute(out var replacedMute);
    var endpoints = await player.GetAudioOutputDevicesAsync();
    foreach (var id in endpoints.Take(2).Select(endpoint => endpoint.Id).Append(""))
    {
        var before = player.CurrentPosition;
        if (!await player.SetAudioOutputDeviceAsync(id)) throw new InvalidOperationException("Device switch failed.");
        await Task.Delay(600);
        if (!player.IsMuted || Math.Abs(player.Volume - 0.2) > 0.02 || player.CurrentPosition <= before)
            throw new InvalidOperationException("Device switch changed mixer settings or stopped playback.");
    }

    await player.SetMuteAsync(false);
    await player.SetVolumeAsync(1);
    await Task.Delay(250);
    session.GetMasterVolume(out var restored);
    session.GetMute(out var restoredMute);
    await player.StopAsync();
    Report(new
    {
        initial,
        reported,
        muted,
        after,
        afterMute = (bool)afterMute,
        replaced,
        replacedMute = (bool)replacedMute,
        restored,
        restoredMute = (bool)restoredMute
    });
}

async Task LiveAsync()
{
    var devices = await player.GetAudioOutputDevicesAsync();
    await player.SetVolumeAsync(1);
    await player.SetMuteAsync(false);
    var flat = new EqualizerSettings { BandGains = [.. new float[10]] };
    await player.ApplyEqualizerSettingsAsync(flat);
    using var audio = new ProcessAudio();
    var ready = FirstProgressAsync(0.2);
    await player.LoadAsync(Track("live.flac"));
    await player.PlayAsync();
    await ready;
    await Task.Delay(600);
    var boost = ClockMs();
    await player.ApplyEqualizerSettingsAsync(new EqualizerSettings { BandGains = [0, 0, 0, 0, 0, 6, 0, 0, 0, 0] });
    await Task.Delay(2500);
    var seek = ClockMs();
    await player.SeekAsync(TimeSpan.FromSeconds(4));
    await Task.Delay(1900);
    var cut = ClockMs();
    await player.ApplyEqualizerSettingsAsync(flat);
    await player.SetReplayGainAsync(-6);
    await Task.Delay(2500);
    await player.SetMuteAsync(true);
    await Task.Delay(600);
    var unmute = ClockMs();
    await player.SetMuteAsync(false);
    await Task.Delay(900);
    var select = ClockMs();
    if (devices.Count == 1)
    {
        if (!await player.SetAudioOutputDeviceAsync(devices[0].Id)) throw new InvalidOperationException("Selection failed.");
        await Task.Delay(1800);
        if (!await player.SetAudioOutputDeviceAsync("")) throw new InvalidOperationException("Reset failed.");
        await Task.Delay(1800);
    }

    var finish = ClockMs();
    if (!player.IsPlaying) throw new InvalidOperationException("Live adjustment stopped playback.");
    var samples = audio.Finish();
    await player.StopAsync();
    var reference = Rms(samples, audio.IndexAt(boost - 350), 200);
    if (reference < threshold) throw new InvalidOperationException("Missing reference tone.");
    double Ratio(double at, int duration = 80) => Rms(samples, audio.IndexAt(at), duration) / reference;
    int? Response(double at, double targetDb)
    {
        var consecutive = 0;
        for (var delay = 0; delay < 2400; delay += 20)
        {
            var db = 20 * Math.Log10(Ratio(at + delay, 20));
            consecutive = Math.Abs(db - targetDb) < 0.25 ? consecutive + 1 : 0;
            if (consecutive == 4) return delay - 60;
        }

        return null;
    }

    Report(new
    {
        boostMs = Response(boost, 6),
        cutMs = Response(cut, -6),
        boostGapMs = audio.LongestGapMs(audio.IndexAt(boost + 700), threshold),
        cutGapMs = audio.LongestGapMs(audio.IndexAt(cut + 700), threshold),
        boostRatio = Ratio(seek - 250),
        afterSeekRatio = Ratio(cut - 250),
        muteRatio = Ratio(unmute - 250),
        unmuteRatio = Ratio(select - 250),
        selectedRatio = devices.Count == 1 ? Ratio(select + 1500) : (double?)null,
        resetRatio = devices.Count == 1 ? Ratio(finish - 250) : (double?)null
    });
}

static double Rms(List<float> samples, int start, int milliseconds) =>
    Math.Sqrt(Enumerable.Range(start, milliseconds * ProcessAudio.SampleRate / 1000)
        .Average(i => samples[i] * (double)samples[i]));

static int Frequency(List<float> samples, int center) =>
    2 * Enumerable.Range(center - ProcessAudio.SampleRate / 4, ProcessAudio.SampleRate / 2)
        .Count(i => samples[i] > 0 && samples[i - 1] <= 0);

static bool IsSignal(float value) => Math.Abs(value) > threshold;
