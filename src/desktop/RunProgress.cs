using System;
using System.Diagnostics;
using System.Linq;

namespace OccultOUC
{
    // One producer per analysis. The UI consumes only the newest complete snapshot.
    internal sealed class RunProgress
    {
        internal ContactSummary FinalContacts;
        readonly Action<EngineEvent> send;
        readonly Stopwatch clock = Stopwatch.StartNew();
        long next, completed, total;
        string stage;
        double firstValid = double.NaN;
        bool hasSeries;
        public string Curve { get; private set; }
        public RunProgress(Action<EngineEvent> receive)
        {
            send = receive;
            Curve = "等待读取完整曝光。";
        }

        string intake, liveState;
        long queued, incomplete;
        public bool Behind { get { return queued > 8; } }

        public void Intake(long ready, long writing, double oldestSeconds)
        {
            bool changed = (queued == 0) != (ready == 0) || (incomplete == 0) != (writing == 0);
            queued=ready; incomplete=writing;
            if (!changed && clock.ElapsedMilliseconds < next) return;
            intake = (ready > 0 ? "完整待处理 " + ready + " 帧，最早已等 " +
                oldestSeconds.ToString("0.0",FieldImage.Inv) + " s" : "") +
                (writing > 0 ? " 相机写入中或文件未就绪（" + writing + "）" : "");
            if (ready == 0 && writing == 0) intake="等待相机下一帧";
            Emit(changed);
        }

        public void EndIntake()
        {
            intake=null;
            queued=incomplete=0;
            Emit(true);
        }

        public void Transition(string state, string key, bool revision)
        {
            liveState=(revision ? "回测修订 · " : "") + state + (key == null ? "" : " · " + System.IO.Path.GetFileName(key));
            if (send != null) send(new EngineEvent { kind="live_event", text=liveState });
            Emit(true);
        }

        public void Recommend(double radius, string description)
        {
            if (send != null) send(new EngineEvent {kind="aperture", text=description, recommendedRadius=radius});
        }

        public void Stage(string name, long count = 0, long maximum = 0)
        {
            bool changed = stage != name || total != maximum;
            if (!changed && completed == count) return;
            stage = name; completed = count; total = maximum;
            Emit(changed || (maximum > 0 && count == maximum));
        }

        public void Explain(string reason)
        {
            if (reason == Curve) return;
            Curve = reason;
            Emit(true);
        }

        void Emit(bool force)
        {
            if (send == null || (!force && clock.ElapsedMilliseconds < next)) return;
            next = clock.ElapsedMilliseconds + 200;
            send(new EngineEvent { kind = "progress", text = stage, completed = completed, total = total, diagnosis = string.Join(" · ", new[]{intake,Curve,liveState}.Where(s=>!string.IsNullOrEmpty(s))) });
        }

        public void Measure(double mid, double raw, double relative, string quality, double referenceSnr = double.NaN, bool differentialPending = false)
        {
            if (!Stats.Finite(raw)) {
                Explain("本帧缺少目标通量（" + quality + "） · " + Failure(quality));
                return;
            }
            if (double.IsNaN(firstValid)) firstValid = mid;
            else if (mid != firstValid) hasSeries = true;
            string message = hasSeries ? "" : "数据量不足，只有 1 个有效测点，至少需要 2 个不同时刻。";
            if (Stats.Finite(relative)) Explain(hasSeries ? "目标光变可用，已取得差分通量。" : message);
            else if (differentialPending) Explain(hasSeries ? "已有目标净通量，正在收集比较星测量。" : message);
            else {
                string reason = Stats.Finite(referenceSnr) && referenceSnr < SequenceField.MinimumTargetSnr
                    ? "参考叠加中目标亮度过低（S/N " + referenceSnr.ToString("0.0", FieldImage.Inv) + "，需要 5），差分基线不可用。"
                    : Failure(quality);
                Explain(message + "已保留目标净通量。" + reason);
            }
        }

        public static string Failure(string quality)
        {
            switch (quality) {
                case "GUIDE_LOST": case "NO_GUIDES": case "TRACK_LOST": return "没有可靠导星或本帧配准失锁。";
                case "NO_SKY": case "NO_BACKGROUND": return "孔径周围缺少可用的背景像素。";
                case "SATURATED": return "测光孔径内有饱和像素。";
                case "TIMESTAMP_MASK": return "孔径与相机时间戳区域重叠。";
                case "EDGE": return "孔径或背景环超出图像边缘。";
                case "INVALID_PIXEL": return "孔径内有无效像素。";
                case "SIZE_CHANGED": return "图像尺寸与参考帧不一致。";
                case "APERTURE_OVERLAP": return "测光孔径发生重叠。";
                case "READ_ERROR": return "原始曝光无法重新读取。";
                case "REFERENCE_NONPOSITIVE": return "比较卫星的净通量不为正，无法计算通量比。";
                case "NO_COMPARISON": return "缺少有效比较星，无法计算差分通量。";
                case "NO_TARGET_BASELINE": return "缺少可靠的目标参考通量，无法计算差分通量。";
                default: return "尚未取得有效测量。";
            }
        }

        public static string Unlocated(SequenceField field, StackImage stack = null)
        {
            if (field == null && stack != null && stack.Rows.All(row => row.GuideDetections == 0))
                return "未识别到可测星点，无法选取导星进行配准。";
            if (field == null) return "本组没有成功配准的曝光，未识别到可用导星。";
            if (field.Plate == null) {
                if (field.Detected == 0) return "未识别到可测星点。";
                if (field.Detected < 5) return "仅检出 " + field.Detected + " 颗可测星点，定位至少需要 5 颗。";
                return "已检出 " + field.Detected + " 颗星，尚未获得可靠的星场匹配。" + field.Note;
            }
            if (!string.IsNullOrEmpty(field.Note)) return field.Note;
            if (!string.IsNullOrEmpty(field.TargetDiagnostic)) return field.TargetDiagnostic;
            if (field.EffectiveQuery == null && !string.IsNullOrEmpty(field.ObjectNote)) return field.ObjectNote;
            if (field.Objects.Count == 0) return string.IsNullOrEmpty(field.EffectiveQuery)
                ? "星场已定位，尚未确定目标。可填写小行星编号或目标 X/Y。"
                : "星场已定位，未找到目标星历与可测星点的对应关系。";
            if (field.Objects.All(o => o.pixel.All(p => p[0] < 0 || p[1] < 0 || p[0] >= field.Width || p[1] >= field.Height)))
                return "目标星历采样位置在视场外。";
            return "目标轨迹附近未能唯一匹配可测星点。";
        }
    }
}
