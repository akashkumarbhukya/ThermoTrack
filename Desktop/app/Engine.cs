using MathNet.Numerics.LinearAlgebra;
using M = MathNet.Numerics.LinearAlgebra.Matrix<double>;
using V = MathNet.Numerics.LinearAlgebra.Vector<double>;
using static System.Math;

record Sample(double At, double[] T, double[] Load, double[] Power, double Hot);
class Forecast
{
    public double Rate = double.NaN, Error = double.NaN, Fit = double.NaN, Bis = double.NaN, Newton = double.NaN;
    public double[] Future = [double.NaN, double.NaN, double.NaN];
    public string Mode = "Gathering data";
    public static double Slope(double[] x, double[] y)
    {
        double a = x.Average(), b = y.Average();
        return x.Select((v, i) => (v - a) * (y[i] - b)).Sum() / x.Sum(v => (v - a) * (v - a));
    }
    public Forecast(Sample[] history, int k, double limit)
    {
        var rows = history.Where(s => double.IsFinite(s.T[k])).ToArray();
        if (rows.Length >= 3)
        {
            var r = rows.TakeLast(10).ToArray();
            Rate = Slope(r.Select(s => s.At).ToArray(), r.Select(s => s.T[k]).ToArray());
        }
        if (rows.Length >= 10)
        {
            var q = M.Build.Dense(rows.Length, 3, (i, j) => Pow(rows[i].At - rows[^1].At, j));
            var z = V.Build.Dense(rows.Length, i => rows[i].T[k]);
            Error = (q * q.QR().Solve(z) - z).L2Norm() / Sqrt(rows.Length);
        }
        var now = history[^1];
        if (!double.IsFinite(now.T[k]))
        {
            Mode = "No temperature";
            return;
        }
        if (now.T[k] >= limit)
            Bis = Newton = 0;
        if (!double.IsFinite(now.Load[k]) || !double.IsFinite(now.Power[k]))
        {
            Mode = "Missing load or power";
            return;
        }
        var data = rows.Where(s => double.IsFinite(s.Load[k]) && double.IsFinite(s.Power[k])).ToArray();
        int n = data.Length;
        if (n < 20)
        {
            Mode = $"Collecting {n} / 20";
            return;
        }
        double[] t = data.Select(s => s.At).ToArray(), y = data.Select(s => s.T[k]).ToArray();
        if (y.Max() - y.Min() < 1e-8)
        {
            Mode = "Flat readings";
            return;
        }
        var d = V.Build.Dense(n, i => { int a = Max(i - 1, 0), b = Min(i + 1, n - 1); return (y[b] - y[a]) / (t[b] - t[a]); });
        var X = M.Build.Dense(n, 4, (i, j) => j switch { 0 => 1, 1 => data[i].Load[k], 2 => data[i].Power[k], _ => y[i] });
        var active = Enumerable.Range(0, 4).Where(j => j == 0 || X.Column(j).Maximum() - X.Column(j).Minimum() > 1e-8 * Max(1, X.Column(j).InfinityNorm())).ToArray();
        var A = M.Build.Dense(n, active.Length, (i, j) => X[i, active[j]]);
        var b = A.PseudoInverse() * d;
        var beta = new double[4];
        for (int i = 0; i < active.Length; i++)
            beta[active[i]] = b[i];
        double ss = d.Sum(v => Pow(v - d.Average(), 2));
        Fit = ss < 1e-14 ? 0 : Clamp(100 * (1 - Pow((A * b - d).L2Norm(), 2) / ss), 0, 100);
        if (active.Length < 4 || A.Rank() < active.Length)
            Fit = Min(30, Fit);
        double c = beta[3], start = y[^1];
        double[] horizon = [300, 600, 1800];
        if (c >= -1e-5)
        {
            Mode = "Linear trend";
            Fit = Min(30, Fit);
            var x = t[^20..];
            var z = y[^20..];
            double slope = Slope(x, z);
            Future = horizon.Select(h => z.Average() + slope * (x[^1] + h - x.Average())).ToArray();
        }
        else
        {
            // Exact solution for fixed load and power, equivalent to the original ode45 problem.
            double eq = -(beta[0] + beta[1] * now.Load[k] + beta[2] * now.Power[k]) / c;
            double Temp(double h) => eq + (start - eq) * Exp(c * h);
            Mode = "Thermal ODE";
            Future = horizon.Select(Temp).ToArray();
            if (start < limit && Temp(1800) >= limit)
            {
                double lo = 0, hi = 1800;
                for (int i = 0; i < 60; i++)
                {
                    double m = (lo + hi) / 2;
                    if (Temp(m) >= limit)
                        hi = m;
                    else
                        lo = m;
                }
                Bis = (lo + hi) / 2;
                lo = 0;
                hi = 1800;
                double x = Bis * .8;
                for (int i = 0; i < 50; i++)
                {
                    double f = Temp(x) - limit;
                    if (Abs(f) < 1e-9)
                        break;
                    if (f > 0)
                        hi = x;
                    else
                        lo = x;
                    double next = x - f / (c * (Temp(x) - eq));
                    x = next > lo && next < hi ? next : (lo + hi) / 2;
                }
                Newton = x;
            }
        }
        for (int i = 0; i < 3; i++)
            if (Future[i] < 0 || Future[i] > 150)
            {
                Future[i] = double.NaN;
                Mode = "Estimate out of range";
            }
    }
}
class Analysis
{
    public static readonly double[] Watch = [75, 70, 55, 90], Warn = [85, 80, 65, 100], Crit = [95, 88, 75, 105];
    public static readonly string[] Names = ["CPU", "GPU", "Drive", "GPU hotspot"];
    public Forecast[] Models;
    public int Level = -1;
    public string Alert = "", Cause = "", Advice = "", Pca = "Waiting for 20 complete samples", Balance = "Missing temperature, power or drive activity";
    public Analysis(Sample[] history)
    {
        var h = history.TakeLast(120).ToArray();
        var p = h[^1];
        Models = Enumerable.Range(0, 3).Select(i => new Forecast(h, i, Crit[i])).ToArray();
        var flags = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            double v = i == 3 ? p.Hot : p.T[i];
            if (!double.IsFinite(v))
                continue;
            int l = v >= Crit[i] ? 3 : v >= Warn[i] ? 2 : v >= Watch[i] ? 1 : 0;
            if (l > 0)
                flags.Add($"{Names[i]} {v:0.#} °C");
            if (i < 3)
            {
                double rise = h.Length >= 11 ? v - h[^11].T[i] : double.NaN, rate = Models[i].Rate, f = Models[i].Future[1];
                int trend = rate >= .04 || rise >= 2 ? 2 : rate >= .015 || rise >= .8 ? 1 : 0;
                if (trend > 0)
                    flags.Add(Names[i] + " rising");
                int risk = f >= Crit[i] ? 2 : f >= Warn[i] ? 1 : 0;
                if (risk > 0)
                    flags.Add($"{Names[i]} in 10 min ~{f:0} °C");
                l = Max(l, Max(trend, risk));
            }
            Level = Max(Level, l);
        }
        Alert = Level < 0 ? "No temperature readings" : flags.Count > 0 ? string.Join("   ·   ", flags) : "Available readings within prototype limits";
        bool cpu = p.T[0] >= 75, gpu = p.T[1] >= 70 || p.Hot >= 90;
        Cause = Level < 0 ? "Some processors require the PawnIO driver for temperature access." :
          cpu && (p.Load[1] >= 70 || p.Power[1] >= 35) ? "GPU workload may be heating the shared cooling system." :
          cpu || Models[0].Rate >= .015 ? p.Load[0] >= 60 || p.Power[0] >= 25 ? "CPU workload or package power may be contributing." : cpu && p.Load[0] < 30 && p.Power[0] < 20 ? "Hot CPU with low load and power. Inspect fans and airflow." : "CPU temperature is elevated or rising." :
          gpu || Models[1].Rate >= .015 ? p.Load[1] >= 60 || p.Power[1] >= 30 ? "GPU workload may be contributing." : "Check GPU cooling and recent workload." :
          p.T[2] >= 55 || Models[2].Rate >= .015 ? p.Load[2] >= 50 ? "Disk activity may be contributing." : "Inspect drive cooling." : "No dominant heat source identified.";
        Advice = Level switch
        {
            3 => "Stop heavy work. If heat persists, shut down normally.",
            2 => "Reduce load and check vents and fans.",
            1 => "Monitor closely before starting heavy work.",
            0 => "Continue monitoring.",
            _ => "Check sensor availability."
        };
        var a = h.Select(s => new[] { s.T[0], s.T[1], s.T[2], s.Load[0], s.Load[1], s.Power[0], s.Power[1], s.Load[3] }).Where(r => r.All(double.IsFinite)).ToArray();
        if (a.Length >= 20)
        {
            var z = M.Build.DenseOfRowArrays(a);
            for (int j = 0; j < 8; j++)
            {
                var col = z.Column(j);
                col -= col.Average();
                if (col.L2Norm() > 1e-10)
                    col /= col.L2Norm();
                z.SetColumn(j, col);
            }
            var sv = z.Svd();
            double total = sv.S.DotProduct(sv.S);
            string[] labels = ["CPU temp", "GPU temp", "Drive temp", "CPU load", "GPU load", "CPU power", "GPU power", "RAM usage"];
            if (total > 1e-12)
                Pca = $"PC1 {100 * Pow(sv.S[0], 2) / total:0.0}%    PC2 {100 * Pow(sv.S[1], 2) / total:0.0}%    Strongest PC1 loading   {labels[sv.VT.Row(0).AbsoluteMaximumIndex()]}";
        }
        if (p.T.All(double.IsFinite) && p.Power.All(double.IsFinite) && double.IsFinite(p.Load[2]))
        {
            var A = M.Build.DenseOfArray(new double[,] { { .31, -.08, -.03 }, { -.08, .30, -.04 }, { -.03, -.04, .19 } });
            double[] q = [p.Power[0] + 5, p.Power[1] + 4.5, .15 * p.Load[2] + 3];
            int Solve(bool gs)
            {
                var x = p.T.ToArray();
                for (int it = 1; it <= 500; it++)
                {
                    var old = x.ToArray();
                    for (int i = 0; i < 3; i++)
                    {
                        double sum = q[i];
                        for (int j = 0; j < 3; j++)
                            if (j != i)
                                sum -= A[i, j] * (gs ? x : old)[j];
                        x[i] = sum / A[i, i];
                    }
                    if (x.Select((v, i) => Abs(v - old[i])).Max() < 1e-4)
                        return it;
                }
                return -1;
            }
            var ev = A.Evd().EigenValues.Select(e => e.Real).ToArray();
            Balance = $"Jacobi {Solve(false)} iterations    Gauss-Seidel {Solve(true)}    Max eigenvalue {ev.Max():0.000}    {(ev.Min() > 0 ? "Stable matrix" : "Review matrix")}";
        }
    }
}
