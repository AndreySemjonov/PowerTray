using System.Text.Json.Serialization;

namespace PowerTray.Services;

public readonly record struct LearnedDrain(double IdleWatts, double WattsPerCpuPercent, double WattsPerBrightnessPercent, double WattsPerGpuPercent)
{
    // What the same work would have used on battery.
    public UsageSlice AsOnBattery(UsageSlice slice) => slice.OnBattery ? slice : slice with
    {
        OnBattery = true,
        DrainWattHours = (IdleWatts + WattsPerCpuPercent * slice.CpuPercent + WattsPerBrightnessPercent * (slice.Brightness ?? 0) + WattsPerGpuPercent * (slice.GpuPercent ?? 0)) * slice.Seconds / 3600
    };
}

// What one app uses on battery, and how much longer the battery lasts without it.
public readonly record struct AppCost(double Watts, TimeSpan Time, bool IsMeasured = false);

// Learns "idle watts + watts per 1% CPU, brightness and GPU" of this PC from minutes on battery (least squares, newer minutes count more).
public sealed class DrainModel
{
    public const int MinutesNeeded = 120;
    private const double KeepPerMinute = 0.9995; // Half the weight is gone after about a day on battery.
    private const double MinSeparation = 0.36; // Of 0-1. Inputs that always change together cannot be told apart.
    private const double MaxCpuShare = 0.85;
    private const double MaxKnownShare = 0.95;

    // The columns of the sums below.
    private const int One = 0, Cpu = 1, Light = 2, Gpu = 3, Watts = 4, Size = 5;
    // With a value that hardly changes there is no slope to see.
    private static readonly double[] MinSpread = [0, 3, 5, 3];
    private static readonly double[] MinWatts = [0, 0.02, 0, 0];
    private static readonly double[] MaxWatts = [0, 5, 0.5, 5];
    // The first set of inputs that gives a sensible answer is used.
    private static readonly int[][] InputSets = [[Cpu, Light, Gpu], [Cpu, Light], [Cpu, Gpu], [Cpu]];

    public static readonly DrainModel Empty = new();

    // Weighted sums of every column times every other one, row by row. All a least squares fit needs.
    public double[] Sums { get; init; } = new double[Size * Size];

    [JsonIgnore]
    public double Minutes => Sums[0];

    // Versions before 0.9.10 saved other sums.
    [JsonIgnore]
    public bool IsUsable => Sums is { Length: Size * Size } && Minutes > 0;

    public DrainModel Add(double cpuPercent, double watts, double? brightness = null, double? gpuPercent = null, double weight = 1)
    {
        double[] minute = [1, cpuPercent, brightness ?? 0, gpuPercent ?? 0, watts];
        return new DrainModel { Sums = Sums.Select((sum, i) => sum * Math.Pow(KeepPerMinute, weight) + weight * minute[i / Size] * minute[i % Size]).ToArray() };
    }

    // Null until there is enough varied data, or when the result makes no physical sense.
    public LearnedDrain? Learned() => Minutes < MinutesNeeded ? null : InputSets.Select(Fit).FirstOrDefault(fit => fit is not null);

    private LearnedDrain? Fit(int[] inputs)
    {
        double Mean(int column) => Sums[column] / Minutes;
        double Covariance(int a, int b) => Sums[a * Size + b] / Minutes - Mean(a) * Mean(b);
        double[] spread = inputs.Select(input => Math.Sqrt(Math.Max(0, Covariance(input, input)))).ToArray();
        if (inputs.Where((input, i) => spread[i] < MinSpread[input]).Any())
        {
            return null;
        }

        // Correlations instead of covariances, so the product of the pivots says how well the inputs can be told apart.
        int count = inputs.Length;
        var rows = new double[count][];
        for (int i = 0; i < count; i++)
        {
            rows[i] = [.. inputs.Select((input, j) => Covariance(inputs[i], input) / (spread[i] * spread[j])), Covariance(inputs[i], Watts) / spread[i]];
        }

        double separation = 1;
        for (int pivot = 0; pivot < count; pivot++)
        {
            separation *= rows[pivot][pivot];
            if (separation < MinSeparation)
            {
                return null;
            }

            for (int row = 0; row < count; row++)
            {
                double factor = row == pivot ? 0 : rows[row][pivot] / rows[pivot][pivot];
                for (int column = pivot; column <= count; column++)
                {
                    rows[row][column] -= factor * rows[pivot][column];
                }
            }
        }

        var perPercent = new double[Size];
        double idle = Mean(Watts);
        for (int i = 0; i < count; i++)
        {
            int input = inputs[i];
            perPercent[input] = rows[i][count] / rows[i][i] / spread[i];
            idle -= perPercent[input] * Mean(input);
            if (perPercent[input] < MinWatts[input] || perPercent[input] > MaxWatts[input])
            {
                return null;
            }
        }

        return idle > 0.5 ? new LearnedDrain(idle, perPercent[Cpu], perPercent[Light], perPercent[Gpu]) : null;
    }

    // The parts of the measured drain that go to CPU work, the screen and the GPU. The last two are 0 until their watts are known.
    public (double Cpu, double Screen, double Gpu) Shares(double cpuPercent, double? brightness, double? gpuPercent, double watts)
    {
        if (Learned() is not { } learned || watts <= 0)
        {
            return (Math.Clamp(cpuPercent / 50d, 0.05, MaxCpuShare), 0, 0); // Rule of thumb until then: 2% of the drain per 1% CPU.
        }

        double cpu = Math.Clamp(learned.WattsPerCpuPercent * cpuPercent / watts, 0, MaxCpuShare);
        double screen = Math.Clamp(learned.WattsPerBrightnessPercent * (brightness ?? 0) / watts, 0, MaxKnownShare - cpu);
        return (cpu, screen, Math.Clamp(learned.WattsPerGpuPercent * (gpuPercent ?? 0) / watts, 0, MaxKnownShare - cpu - screen));
    }

    public string Describe() => Learned() is { } learned
        ? $"This PC: {learned.IdleWatts:N1} W idle + {learned.WattsPerCpuPercent:N2} W per 1% CPU" +
            (learned.WattsPerGpuPercent > 0 ? $" + {learned.WattsPerGpuPercent:N2} W per 1% GPU" : "") +
            (learned.WattsPerBrightnessPercent > 0 ? $" + {learned.WattsPerBrightnessPercent * 100:N1} W screen at full brightness." : ".")
        : $"Rough estimate: {LearningText}.";

    public string LearningText => Minutes < MinutesNeeded
        ? $"learning this PC, {Minutes:N0} of {MinutesNeeded} min on battery"
        : "CPU use on battery was too steady to learn from";
}
