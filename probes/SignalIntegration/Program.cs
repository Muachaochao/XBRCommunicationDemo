using System.Drawing;
using HslCommunication.Algorithms.Fourier;
using HslCommunication.Algorithms.PID;
using Xbr.Communication;

int count = 0;
void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
    count++;
}
void Invalid(Action call, string name)
{
    try { call(); throw new Exception("Invalid value accepted " + name); }
    catch (ArgumentException) { count++; }
}
void Image(double[] values, bool sqrt)
{
    var copy = values.ToArray();
    using var stream = new MemoryStream(SignalLab.SpectrumImage(values, sqrt));
    using var picture = new Bitmap(stream);
    Check(picture.Width == 1000 && picture.Height == 600, "FFT image");
    Check(copy.SequenceEqual(values), "Rendering changed signal");
}
var start = DateTimeOffset.Parse("2026-01-01T00:00:00+08:00");
var tag = new TagDefinition("流量", "100", "double");
var samples = Enumerable.Range(0, 51).Select(i => new TagSample(tag, start.AddMilliseconds(i * 100), i.ToString(), i + 1e-10)).ToArray();
var snap = SignalSnapshot.Capture(samples, null);
Check(snap.Values.Length == 32 && snap.Values[0] == 19 + 1e-10 && snap.Times[^1] == samples[^1].Timestamp, "Recent power-of-two block");
Check(SignalSnapshot.Capture(samples, TimeSpan.FromSeconds(1.5)).Values.Length == 16, "Exact window cutoff");
Invalid(() => SignalSnapshot.Capture(samples, TimeSpan.FromSeconds(1.49)), "Not enough samples within view");
Invalid(() => SignalSnapshot.Capture([], null), "Empty selection");
var signalFrame = SignalLab.Transform(snap.Values, .002);
Check(signalFrame.Samples.SequenceEqual(snap.Values) && snap.Csv(signalFrame).Contains(snap.Times[0].ToString("O")), "Timestamped CSV, preserves doubles");
Invalid(() => snap.Csv(SignalLab.Transform(new double[32])), "Unrelated data");
foreach (var bad in new[] {
    samples[^3] with { NumericValue=null },
    samples[^3] with { NumericValue=double.PositiveInfinity },
    samples[^3] with { Tag=tag with { Address="200" } },
    samples[^3] with { Timestamp=samples[^2].Timestamp },
    samples[^3] with { Error="timeout" } })
{
    var invalid = samples.ToArray();
    invalid[^3] = bad;
    Invalid(() => SignalSnapshot.Capture(invalid, null), "Discontinuous signal");
}
samples[24] = samples[24] with { Error = "timeout" };
Check(SignalSnapshot.Capture(samples, null).Values.Length == 16, "Recover after gap");

foreach (var shape in new[] { Waveform.Square, Waveform.Sine, Waveform.Pulse })
{
    var data = SignalLab.Wave(shape);
    var raw = data.ToArray();
    var result = SignalLab.Transform(data);
    Check(data.SequenceEqual(raw) && result.Samples.SequenceEqual(raw), "Input preserved");
    Check(result.Filtered.Length == 0 && result.Spectrum.Length == 256, "256 point FFT");
    Check(result.Spectrum.SequenceEqual(FFTHelper.FFT(raw.ToArray())), "Spectrum");
    Check(result.Peak is >= 1 and <= 128, "Peak");
    Check(result.Csv().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 257, "CSV length");
    switch (shape)
    {
        case Waveform.Square:
            Check(data.Take(128).All(x => x == 5) && data.Skip(128).All(x => x == 0), "Square");
            Check(Math.Abs(result.Spectrum[0] - 640) < .001, "Square DC");
            break;
        case Waveform.Sine:
            Check(Math.Abs(result.Spectrum[1] - 768) < .01 && Math.Abs(result.Spectrum[8] - 64) < .01, "Two tones");
            break;
        case Waveform.Pulse:
            Check(data.Count(x => x == -5) == 19 && data[140] == 0 && data[141] == -5 && data[159] == -5 && data[160] == 0, "Pulse");
            break;
    }
    foreach (double factor in new[] { 0, .002, .02, .8, 1 })
    {
        var next = SignalLab.Transform(data, factor);
        Check(next.Spectrum.SequenceEqual(result.Spectrum), "Unchanged spectrum");
        Check(next.Filtered.SequenceEqual(FFTFilter.FilterFFT(raw.ToArray(), factor)), "Double filter");
        Check(data.SequenceEqual(raw), "Source untouched by filter");
    }
    Image(data, false);
}

var noisy = SignalLab.NoisySine(new Random(1234));
var input = noisy.ToArray();
Check(noisy.Length == 1024 && noisy.SequenceEqual(SignalLab.NoisySine(new Random(1234))), "Repeatable source");
foreach (double factor in new[] { 0, .002, .02, .8, 1 })
{
    var filtered = SignalLab.Filter(noisy, factor);
    Check(noisy.SequenceEqual(input), "Original noise preserved");
    Check(filtered.Filtered.SequenceEqual(FFTFilter.FilterFFT(input.ToArray(), factor).Select(v => (double)v)), "Single filter");
}
var signal = SignalLab.Filter(input, .002);
Image(signal.Samples, false);
Image(signal.Samples, true);
Invalid(() => SignalLab.Transform(new double[101]), "length");
Invalid(() => SignalLab.Transform(new double[0]), "empty");
Invalid(() => SignalLab.Transform(Enumerable.Repeat(double.NaN, 256).ToArray()), "NaN");
Invalid(() => SignalLab.Filter(noisy, 1.1), "above one");
Invalid(() => SignalLab.Filter(noisy, -.1), "negative");
Invalid(() => SignalLab.Filter(noisy, double.NaN), "NaN coefficient");

var experiment = new PidExperiment();
var reference = new PIDHelper();
Check(experiment.Active == new PidParameters(0, 0, 0, 2) && experiment.Goal == 0, "Initial PID");
experiment.Apply(new(.7, .4, 0, 2));
reference.Kp = .7; reference.Ki = .4; reference.Kd = 0; reference.DeadBand = 2;
foreach (var goal in new[] { 100d, 40.5, -50d, 0d })
{
    reference.SetValue = goal;
    experiment.SetGoal(goal);
    var actual = Enumerable.Range(0, 200).Select(_ => experiment.Tick()).ToArray();
    Check(actual.All(x => x.Setpoint == goal && x.Output == reference.PidCalculate()), "PID " + goal);
    Check(actual.All(x => x.Error == goal - x.Output), "Error");
}
Check(experiment.Ticks == 800 && experiment.Samples.Length == PidExperiment.Window && experiment.Samples[0].Tick == 201, "Window");
Check(experiment.Csv().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 601, "PID CSV");
Invalid(() => experiment.Apply(new(.7, .4, -.1, -1)), "deadband");
Invalid(() => experiment.SetGoal(double.NaN), "setpoint");
experiment.Reset();
Check(experiment.Ticks == 0 && experiment.Samples.Length == 0 && experiment.Tick().Output == 0, "Reset");
Console.WriteLine($"Signals: {count} checks, FFT 3 x 256, filter 1024, 5 spectrum images, PID 800 updates.");
