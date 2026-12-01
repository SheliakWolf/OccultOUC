using System;

namespace OccultOUC
{
    // A lack of image evidence can be remedied by collecting more photons.
    // Configuration, catalog corruption and input errors take their normal error paths.
    internal sealed class PlateEvidenceException : Exception
    {
        public PlateEvidenceException(string message) : base(message) { }
    }

    internal sealed class PlateExposureLimitException : Exception
    {
        public readonly double Integrated;
        public PlateExposureLimitException(double integrated, double next)
            : base(string.Format(FieldImage.Inv,
                "仍无法获得可靠的星场匹配。已配准并叠加 {0:0.######} 秒曝光{1}；补叠上限为 120 秒。星表覆盖不足或帧头坐标不符也会导致此问题。若已确认目标，可在手动参数中填写目标 X/Y 进行像素测光（序列首帧，坐标从 0 起）。",
                integrated, next == 0 ? "" : "，再加入下一张完整曝光将超过上限"))
        {
            Integrated = integrated;
        }
    }

    internal static class PlateRecovery
    {
        internal const double MaxExposure = 120;
        internal const double ProbeSeconds = 5;
        // Compensate only for binary rounding of EXPTIME additions.
        internal const double Epsilon = 1e-8;
    }
}
