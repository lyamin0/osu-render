// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// Ported from ppy/osu DifficultyCalculationUtils.cs

namespace OsuRender.Core.Difficulty;

public static class DiffUtils
{
    public static double BPMToMilliseconds(double bpm, int delimiter = 4) => 60000.0 / delimiter / bpm;
    public static double MillisecondsToBPM(double ms, int delimiter = 4) => 60000.0 / (ms * delimiter);

    public static double Logistic(double x, double midpointOffset, double multiplier, double maxValue = 1) =>
        maxValue / (1 + Math.Exp(multiplier * (midpointOffset - x)));

    public static double Logistic(double exponent, double maxValue = 1) =>
        maxValue / (1 + Math.Exp(exponent));

    public static double Norm(double p, params double[] values) =>
        Math.Pow(values.Sum(x => Math.Pow(x, p)), 1.0 / p);

    public static double Smoothstep(double x, double start, double end)
    {
        x = Math.Clamp((x - start) / (end - start), 0.0, 1.0);
        return x * x * (3.0 - 2.0 * x);
    }

    public static double Smootherstep(double x, double start, double end)
    {
        x = Math.Clamp((x - start) / (end - start), 0.0, 1.0);
        return x * x * x * (x * (6.0 * x - 15.0) + 10.0);
    }

    public static double SmoothstepBellCurve(double x, double mean = 0.5, double width = 0.5)
    {
        x -= mean;
        x = x > 0 ? (width - x) : (width + x);
        return Smoothstep(x, 0, width);
    }

    public static double ReverseLerp(double x, double start, double end) =>
        Math.Clamp((x - start) / (end - start), 0.0, 1.0);

    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    public static double DegreesToRadians(double deg) => deg * (Math.PI / 180.0);

    public static double Erf(double x)
    {
        if (x == 0) return 0;
        if (double.IsPositiveInfinity(x)) return 1;
        if (double.IsNegativeInfinity(x)) return -1;
        if (double.IsNaN(x)) return double.NaN;

        double t = 1.0 / (1.0 + 0.3275911 * Math.Abs(x));
        double tau = t * (0.254829592
                          + t * (-0.284496736
                                 + t * (1.421413741
                                        + t * (-1.453152027
                                               + t * 1.061405429))));
        double erf = 1.0 - tau * Math.Exp(-x * x);
        return x >= 0 ? erf : -erf;
    }

    public static double ErfInv(double x)
    {
        if (x <= -1) return double.NegativeInfinity;
        if (x >= 1) return double.PositiveInfinity;
        if (x == 0) return 0;

        const double a = 0.147;
        double sgn = Math.Sign(x);
        x = Math.Abs(x);

        double ln = Math.Log(1 - x * x);
        double t1 = 2 / (Math.PI * a) + ln / 2;
        double t2 = ln / a;
        double baseApprox = Math.Sqrt(t1 * t1 - t2) - t1;
        double c = x >= 0.85 ? Math.Pow((x - 0.85) / 0.293, 8) : 0;
        return sgn * (Math.Sqrt(baseApprox) + c);
    }

    public static double DifficultyRange(double difficulty, double min, double mid, double max)
    {
        if (difficulty > 5.0)
            return mid + (max - mid) * (difficulty - 5.0) / 5.0;
        if (difficulty < 5.0)
            return mid - (mid - min) * (5.0 - difficulty) / 5.0;
        return mid;
    }

    public static double InverseDifficultyRange(double val, double min, double mid, double max)
    {
        if (val < mid)
            return 5.0 + (val - mid) / (max - mid) * 5.0;
        if (val > mid)
            return 5.0 - (val - mid) / (min - mid) * 5.0;
        return 5.0;
    }
}
