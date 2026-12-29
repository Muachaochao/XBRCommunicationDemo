using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using HslCommunication.Algorithms.Fourier;
using HslCommunication.Algorithms.PID;

namespace Xbr.Communication;

public enum Waveform { Square, Sine, Pulse, Noise }
public sealed record SignalFrame(double[] Samples, double[] Spectrum, double[] Filtered, double Factor)
{
    public int Peak => Array.IndexOf(Spectrum, Spectrum.Skip(1).Take(Spectrum.Length / 2).Max(), 1);
    public double Rms => Math.Sqrt(Samples.Average(value => value * value));

    public string Csv()
    {
        StringBuilder text = new("序号,原始值,滤波值,频谱幅值\r\n");
        for (int i = 0; i < Samples.Length; i++)
        {
            string output = Filtered.Length == 0 ? "" : Filtered[i].ToString("R", CultureInfo.InvariantCulture);
            text.AppendLine(FormattableString.Invariant($"{i},{Samples[i]:R},{output},{Spectrum[i]:R}"));
        }
        return text.ToString();
    }
}

public sealed record SignalSnapshot(TagDefinition Tag, DateTimeOffset[] Times, double[] Values)
{
    public static SignalSnapshot Capture(IReadOnlyList<TagSample> samples, TimeSpan? window)
    {
        // Avoid bridging failures, address edits and clock reversals with artificial zeros.
        int valid = 0;
        for (int i = samples.Count - 1; i >= 0; i--)
        {
            var item = samples[i];
            if (!item.Success || item.NumericValue is not double value || !double.IsFinite(value) ||
                item.Tag != samples[^1].Tag || (window.HasValue && samples[^1].Timestamp - item.Timestamp > window.Value) ||
                (i + 1 < samples.Count && samples[i + 1].Timestamp <= item.Timestamp))
                break;
            valid++;
        }
        if (valid < 16) throw new ArgumentException($"在所选时间窗内需至少 16 个连续有效采样点，当前有 {valid} 个。");
        int size = 16;
        while (size < 65536 && size * 2 <= valid) size *= 2;
        var data = samples.TakeLast(size).ToArray();
        return new(data[0].Tag, data.Select(item => item.Timestamp).ToArray(), data.Select(item => item.NumericValue!.Value).ToArray());
    }
    public string Csv(SignalFrame frame)
    {
        if (!frame.Samples.SequenceEqual(Values) || frame.Samples.Length != Times.Length)
            throw new ArgumentException("采样点与原始记录不一致。");
        var rows = frame.Csv().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        StringBuilder text = new("采样时间," + rows[0] + "\r\n");
        for (int i = 0; i < Times.Length; i++) text.AppendLine($"{Times[i]:O},{rows[i + 1]}");
        return text.ToString();
    }
}

public static class SignalLab
{
    public static bool Supports(string form) => form is "FourierTransform" or "FourierFilter" or "FormPid";

    // The original's third (mixed) signal is a negative rectangular pulse from 141 to 159.
    public static double[] Wave(Waveform shape)
    {
        var samples = new double[256];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = shape switch
            {
                Waveform.Square => i < 128 ? 5 : 0,
                Waveform.Sine => 6 * Math.Sin(i * Math.PI / 128) + 5 + .5 * Math.Cos(i * 8 * Math.PI / 128),
                Waveform.Pulse => i is > 140 and < 160 ? -5 : 0,
                _ => throw new ArgumentException("请选择方波、正弦波或混合波。")
            };
        return samples;
    }

    public static float[] NoisySine(Random random)
    {
        var values = new float[1024];
        for (int i = 0; i < values.Length; i++)
        {
            var sine = (float)(Math.Sin(2 * Math.PI * i / 500) * 50 + 40);
            values[i] = random.Next(100) < 50 ? sine + random.Next(101) / 20f - 2 : sine;
        }
        return values;
    }

    private static void Check(int length, double factor)
    {
        if (length < 16 || length > 65536 || (length & (length - 1)) != 0)
            throw new ArgumentException("请选择 16 到 65536 之间、长度为 2 的幂的采样序列。");
        if (!double.IsFinite(factor) || factor is < 0 or > 1) throw new ArgumentException("滤波系数需在 0 到 1 之间。");
    }

    public static SignalFrame Transform(double[] samples, double? factor = null)
    {
        Check(samples.Length, factor ?? 0);
        if (samples.Any(x => !double.IsFinite(x))) throw new ArgumentException("采样值需要是有限数字。");
        // FFT writes its input buffer. Keep the samples and each calculation independent.
        var spectrum = FFTHelper.FFT(samples.ToArray());
        var filtered = factor.HasValue ? FFTFilter.FilterFFT(samples.ToArray(), factor.Value) : [];
        return new(samples.ToArray(), spectrum, filtered, factor ?? 0);
    }

    public static SignalFrame Filter(float[] samples, double factor)
    {
        Check(samples.Length, factor);
        if (samples.Any(x => !float.IsFinite(x))) throw new ArgumentException("采样值需要是有限数字。");
        var filtered = FFTFilter.FilterFFT(samples.ToArray(), factor);
        var data = Array.ConvertAll(samples, x => (double)x);
        var spectrum = FFTHelper.FFT(data.ToArray());
        return new(data, spectrum, Array.ConvertAll(filtered, x => (double)x), factor);
    }

    public static byte[] SpectrumImage(double[] samples, bool squareRoot)
    {
        Check(samples.Length, 0);
        using var image = FFTHelper.GetFFTImage(samples.ToArray(), 1000, 600, Color.Blue, squareRoot);
        using var bytes = new MemoryStream();
        image.Save(bytes, ImageFormat.Png);
        return bytes.ToArray();
    }
}

public sealed record PidParameters(double Kp, double Ki, double Kd, double DeadBand);
public sealed record PidPoint(long Tick, double Setpoint, double Output)
{
    public double Seconds => Tick * .1;
    public double Error => Setpoint - Output;
}

public sealed class PidExperiment
{
    public const int IntervalMs = 100;
    public const int Window = 600;
    private PIDHelper calculation = new();
    private readonly Queue<PidPoint> timeline = [];
    public long Ticks { get; private set; }
    public double Goal => calculation.SetValue;
    public PidParameters Active => new(calculation.Kp, calculation.Ki, calculation.Kd, calculation.DeadBand);
    public PidPoint[] Samples => timeline.ToArray();

    public void SetGoal(double target)
    {
        if (!double.IsFinite(target)) throw new ArgumentException("目标值无效。");
        calculation.SetValue = target;
    }

    public void Apply(PidParameters values)
    {
        if (!double.IsFinite(values.Kp) || !double.IsFinite(values.Ki) || !double.IsFinite(values.Kd) ||
            !double.IsFinite(values.DeadBand) || values.DeadBand < 0) throw new ArgumentException("请核对 PID 参数，死区不能小于零。");
        calculation.Kp = values.Kp;
        calculation.Ki = values.Ki;
        calculation.Kd = values.Kd;
        calculation.DeadBand = values.DeadBand;
    }

    public PidPoint Tick()
    {
        var output = calculation.PidCalculate();
        if (!float.IsFinite((float)output))
            throw new InvalidOperationException("输出已超出曲线范围，请先检查增益再复位。");
        var current = new PidPoint(++Ticks, Goal, output);
        if (timeline.Count == Window) timeline.Dequeue();
        timeline.Enqueue(current);
        return current;
    }

    public void Reset()
    {
        calculation = new();
        Ticks = 0;
        timeline.Clear();
    }

    public string Csv()
    {
        StringBuilder text = new("秒,设定值,输出,误差\r\n");
        foreach (var point in timeline)
            text.AppendLine(FormattableString.Invariant($"{point.Seconds:F1},{point.Setpoint:R},{point.Output:R},{point.Error:R}"));
        return text.ToString();
    }
}
