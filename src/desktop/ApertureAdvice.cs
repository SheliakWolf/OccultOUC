using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace OccultOUC
{
    internal static partial class Kernels
    {
        [DllImport(Photo)]
        internal static extern int recommend_aperture(float[] image, int width, int height,
            double x, double y, double[] radii, int count, double gain, double saturation,
            int overlay, [Out] double[] snr, [Out] double[] net);
    }

    // Keep only scalar trial scores. Never change the measurement radius of a running series.
    internal sealed class ApertureAdvice
    {
        const int Samples = 32;
        readonly double configured;
        readonly double[] radii, snr, net, rates = new double[Samples];
        readonly double[,] scores;
        int count, basis, attempts;
        double exposure;
        public double? Recommended { get; private set; }
        public double Improvement { get; private set; }
        public int Used { get; private set; }
        public ApertureAdvice(double radius)
        {
            configured = radius;
            radii = new[] {.75,.875,1,1.125,1.25}.Select(f => Math.Max(1, f * radius))
                .Where(r => r <= 32).Distinct().ToArray();
            snr = new double[radii.Length];
            net = new double[radii.Length];
            scores = new double[Samples,radii.Length];
        }

        public void Sample(FieldImage f, double x, double y, int group, double seconds,
            double? gain, RunProgress progress)
        {
            if (Recommended.HasValue || configured < 1 || configured > 32 || !(seconds > 0)) return;
            if (group != basis || seconds != exposure) {
                count = attempts = 0;
                basis = group;
                exposure = seconds;
            }
            if (attempts >= 96) return;
            attempts++;
            Stats.Check(Kernels.recommend_aperture(f.Pixels, f.Width, f.Height, x, y, radii,
                radii.Length, gain ?? 0, f.Saturation(), f.Cards.ContainsKey("GPS_SEQ") ? 1 : 0, snr, net));
            int current = Array.IndexOf(radii, configured);
            if (!(snr[current] >= 5)) return;
            rates[count] = net[current] / seconds;
            for (int i = 0; i < radii.Length; i++) scores[count,i] = snr[i];
            count++;
            if (count < 20) return;
            var baseline = rates.Take(count);
            double median = Stats.Median(baseline), scatter = Stats.Mad(baseline);
            var usable = Enumerable.Range(0,count).Where(j => rates[j] >= median -
                3 * Math.Max(scatter, Math.Abs(rates[j]) / scores[j,current])).ToArray();
            if (usable.Length < 20) {
                if (count == Samples) count = 0;
                return;
            }
            int best = current;
            var medians = new double[radii.Length];
            for (int i = 0; i < radii.Length; i++) {
                var values = usable.Select(j => scores[j,i]).Where(Stats.Finite).ToArray();
                medians[i] = values.Length == usable.Length ? Stats.Median(values) : double.NegativeInfinity;
            }
            for (int i = 0; i < radii.Length; i++)
                if (medians[i] > medians[best] || (medians[i] == medians[best] &&
                    Math.Abs(radii[i]-configured) < Math.Abs(radii[best]-configured))) best = i;
            Used = usable.Length;
            Recommended = radii[best];
            Improvement = medians[best] / medians[current] - 1;
            progress.Recommend(Recommended.Value, Description);
        }

        public string Description { get { return Recommended.HasValue ? string.Format(FieldImage.Inv,
            "建议孔径 {0:G6} px（当前 {1:G6} px，{2} 帧，中位 SNR 增益 {3:P1}）",
            Recommended, configured, Used, Improvement) : "有效基线样本不足或半径超出 1–32 px 推荐范围"; } }
    }
}
