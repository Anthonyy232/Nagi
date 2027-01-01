using System.Diagnostics;
using System.Text.Json;
using ATL;
using ATL.AudioData;

var scenario = args[0];
var count = scenario switch
{
    "mp3" => 80,
    "flac" or "write" => 12,
    _ => throw new ArgumentException(nameof(scenario))
};
var workers = Math.Min(int.Parse(args[1]), count);
var paths = Enumerable.Range(1, count).Select(i =>
{
    if (scenario != "write") return $"{i:00}.{scenario}";
    var extension = i % 2 == 1 ? "mp3" : "flac";
    var path = $"{i:00}.{extension}";
    File.Copy(Path.Combine("..", $"source.{extension}"), path);
    return path;
}).ToArray();

Settings.FileBufferSize = 1024;
var errors = new string?[count];
var formats = new string?[count];
var timer = new Stopwatch();
using var start = new Barrier(workers, _ => timer.Start());
var tasks = Enumerable.Range(0, workers)
    .Select(worker => Task.Factory.StartNew(() => Run(worker), TaskCreationOptions.LongRunning)).ToArray();
await Task.WhenAll(tasks);
timer.Stop();
Console.WriteLine(JsonSerializer.Serialize(new
{
    workers,
    elapsedMs = timer.Elapsed.TotalMilliseconds,
    errors = Failures(errors),
    formats = Failures(formats)
}));

Dictionary<string, string?> Failures(string?[] results) =>
    paths.Zip(results).Where(pair => pair.Second != null).ToDictionary(pair => pair.First, pair => pair.Second);

void Run(int worker)
{
    start.SignalAndWait();
    for (var i = worker; i < paths.Length; i += workers)
    {
        try
        {
            var options = new ReadWriteOptions
            {
                DisplayValueSeparator = '\u001F',
                ID3v2_separatev2v3Values = false,
                LoadPicturesOnDemand = scenario == "write"
            };
            if (scenario == "write")
            {
                if (!Write(paths[i], i + 1, options)) errors[i] = "Save returned false";
                continue;
            }

            var read = new Track(paths[i], options);
            if (read.Title != $"Track {i + 1:00}" || !read.AudioFormat.Readable ||
                read.AudioFormat.MainID == Format.UNKNOWN_FORMAT.MainID)
                errors[i] = $"Title '{read.Title}', audio format '{read.AudioFormat.Name}'";

            var metadata = scenario == "mp3" ? MetadataTypes.ID3V2 : MetadataTypes.Vorbis;
            var codec = scenario == "mp3" ? AudioCodecs.MPEG : AudioCodecs.FLAC;
            if (!read.MetadataFormats.Any(f => f.MainID == metadata) || read.AudioFormat.DataFormat.MainID != codec)
                formats[i] = $"Metadata '{string.Join(", ", read.MetadataFormats.Select(f => f.Name))}', codec '{read.AudioFormat.DataFormat.Name}'";
        }
        catch (Exception ex)
        {
            errors[i] = ex.ToString();
        }
    }
}

static bool Write(string path, int number, ReadWriteOptions options)
{
    using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
    var track = new Track(stream, Path.GetExtension(path), options);
    track.AdditionalFields["REPLAYGAIN_TRACK_GAIN"] = FormattableString.Invariant($"{-number - 0.25:F2} dB");
    track.AdditionalFields["REPLAYGAIN_TRACK_PEAK"] = FormattableString.Invariant($"{number / 100.0:F6}");
    var saved = track.Save();
    stream.Flush();
    return saved;
}
