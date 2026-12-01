using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace OccultOUC
{
    internal sealed class RecoveredReference
    {
        public StackImage Stack;
        public SequenceField Field;
        public string GridPath;
        public double[] TargetPixel;
    }

    internal static class ReferenceRecovery
    {
        internal static bool SameObservation(FieldImage a, FieldImage b)
        {
            foreach (string key in new[] { "OBJECT", "FILTER", "INSTRUME", "XBINNING", "YBINNING", "XORGSUBF", "YORGSUBF" })
                if (a.Cards.ContainsKey(key) && b.Cards.ContainsKey(key) &&
                    !string.Equals(a.Card(key).Trim(), b.Card(key).Trim(), StringComparison.OrdinalIgnoreCase))
                    return false;
            return a.Width == b.Width && a.Height == b.Height &&
                   a.Cards.ContainsKey("GPS_SEQ") == b.Cards.ContainsKey("GPS_SEQ");
        }

        public static RecoveredReference Acquire(List<Exposure> science, Dictionary<string, object> request,
            string data, Action<string> log, CancellationToken stop, FieldImage sequenceWcs, RunProgress progress = null)
        {
            progress = progress ?? new RunProgress(null);
            progress.Stage("正在补叠曝光以定位星场");
            var options = new Dictionary<string, object>(request);
            options["stack_seconds"] = 0.0;
            options["update_seconds"] = PlateRecovery.ProbeSeconds;
            string selected = (string)request["source"];
            string external = (string)request["reference_path"];
            var original = science[0];
            var first = FieldImage.Read(external ?? original.Path);
            var target = (double[])request["target_pixel"];
            using (var stack = new RollingStack(options, false))
            {
                stack.LimitPlateExposure = stack.RecoveringPlate = stack.ProbeForPlate = true;
                if (external != null) stack.SeedReference(external, first);
                double lastExposure = 0;
                long lastAccepted = 0;
                RecoveredReference solved = null;
                Action<StackImage> probe = s =>
                {
                    stop.ThrowIfCancellationRequested();
                    if (s == null || solved != null) return;
                    if (s.Accepted == 0) {
                        progress.Explain(RunProgress.Unlocated(null,s));
                        return;
                    }
                    lastAccepted = s.Accepted;
                    lastExposure = s.Exposure;
                    s.Image.UseSequenceWcs(sequenceWcs);
                    var field = SequenceField.FitStack(s.Image, s.Coverage, s.Accepted, request, data, null);
                    if (field.Plate == null)
                    {
                        progress.Explain(RunProgress.Unlocated(field));
                        if (!field.NeedsMoreStars) throw new InvalidDataException(field.Note);
                        log(string.Format(FieldImage.Inv, "补叠：已配准 {0} 帧，累计曝光 {1:0.######}/120 秒，{2} 颗可用星。", s.Accepted, s.Exposure, field.Detected));
                        return;
                    }
                    // A first exposure without independent guides can precede the grid anchor.
                    // Transfer any user-specified aperture from its own frame onto the solved grid.
                    double[] translated = target;
                    if (target != null && !string.Equals(stack.GridPath, external ?? original.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        var offset = new Tracker(s.Image, field.XY, target).Track(first);
                        if (!offset.Good) return;
                        translated = new[] { target[0] - offset.X, target[1] - offset.Y };
                    }
                    solved = new RecoveredReference { Stack = s, Field = field, GridPath = stack.GridPath, TargetPixel = translated };
                    log(string.Format(FieldImage.Inv, "补叠解析成功：{0} 帧，累计曝光 {1:0.######} 秒。", s.Accepted, s.Exposure));
                };
                Action<Exposure, FieldImage> add = (row, f) =>
                {
                    stop.ThrowIfCancellationRequested();
                    if (stack.NeedFinalProbe(row.Seconds)) probe(stack.Flush());
                    if (solved != null) return;
                    probe(stack.Add(row, f));
                    if (solved != null) return;
                    if (stack.FullPlateBudget)
                    {
                        probe(stack.Flush());
                        if (solved == null) throw new PlateExposureLimitException(stack.Integrated, 0);
                    }
                };
                log("参考图尚未获得可靠的星场匹配，开始按亮导星配准补叠，累计曝光上限 120 秒。");
                float[] buffer = null;
                int inspected = 0;
                foreach (var row in science)
                {
                    progress.Stage("正在补叠曝光以定位星场", ++inspected, science.Count);
                    stop.ThrowIfCancellationRequested();
                    if (!Stats.Finite(row.Seconds) || row.Seconds <= 0) continue;
                    var f = row.Read(buffer);
                    buffer = f.Pixels;
                    OfflineSequence.Geometry(first, f, false);
                    add(row, f);
                    if (solved != null) return solved;
                }
                probe(stack.Flush());
                if (solved != null) return solved;
                // For a selected file, use subsequent compatible siblings only as
                // a detection reference. The requested science rows stay exactly as selected.
                if (File.Exists(selected))
                {
                    progress.Stage("正在扫描同目录的后续曝光以补叠");
                    using (var done = CancellationTokenSource.CreateLinkedTokenSource(stop))
                    {
                        ExposureScan.Run(Path.GetDirectoryName(Path.GetFullPath(selected)), true, null, done.Token,
                            (row, f) =>
                            {
                                add(row, f);
                                if (solved != null) done.Cancel();
                            }, () => { }, log, (path, header) =>
                                header.Midpoint > original.Mid &&
                                header.Number("EXPTIME") <= ((double?)request["max_exposure"] ?? double.PositiveInfinity) &&
                                !string.Equals(path, external, StringComparison.OrdinalIgnoreCase) && SameObservation(first, header));
                    }
                    stop.ThrowIfCancellationRequested();
                    probe(stack.Flush());
                }
                if (solved != null) return solved;
                throw new InvalidDataException(string.Format(FieldImage.Inv,
                    "已读完可用曝光；最后一组成功配准 {0} 帧，累计曝光 {1:0.######} 秒，仍无法定位。若相机还在拍摄，可使用实时扫描等待新帧。",
                    lastAccepted, lastExposure));
            }
        }
    }
}
