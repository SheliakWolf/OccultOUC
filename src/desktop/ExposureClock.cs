using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OccultOUC
{
    internal sealed partial class FieldImage
    {
        readonly HashSet<string> GpsDateCards = new HashSet<string>();

        bool TryTimestamp(string key, out long ticks)
        {
            ticks = 0;
            string value = Card(key);
            // Require the observation date. A time of day alone would be parsed
            // against the computer's current date.
            if (value.Length < 19 || value[4] != '-' || value[7] != '-') return false;
            int dot = value.IndexOf('.');
            if (dot >= 0) {
                int end = dot + 1;
                while (end < value.Length && char.IsDigit(value[end])) end++;
                if (end > dot + 8) value = value.Remove(dot + 8, end - dot - 8);
            }
            DateTimeOffset utc;
            if (!DateTimeOffset.TryParse(value, Inv, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc))
                return false;
            ticks = utc.UtcDateTime.Ticks;
            return true;
        }

        internal bool GpsUnavailable()
        {
            string status = Card("GPSSTAT").Trim().ToLowerInvariant();
            return status == "unlocked" || status == "not locked" || status == "no lock" ||
                status == "no fix" || status == "invalid" || status == "disabled" ||
                status == "0 sats" || status == "0 satellites";
        }

        void UseTime(long ticks, string source)
        {
            Midpoint = ((ticks - Epoch.Ticks) / 10) / 1e6;
            Clock = source;
        }

        static bool PlausibleInterval(long start, long end, double exposure, bool gpsDuration)
        {
            if (end <= start) return false;
            if (!(exposure > 0) || !Stats.Finite(exposure)) return true;
            // Some cameras round both GPS shutter cards to whole seconds.
            // Across a second boundary that makes a short exposure appear to last 1 s.
            bool wholeSeconds = start % TimeSpan.TicksPerSecond == 0 && end % TimeSpan.TicksPerSecond == 0;
            if (!gpsDuration && !wholeSeconds) return true;
            double duration = (end - start) / (double)TimeSpan.TicksPerSecond;
            return Math.Abs(duration - exposure) <= Math.Max(.002, .10 * exposure);
        }

        bool TryGpsTime(double exposure, bool gpsDuration)
        {
            long start, end, stamp;
            bool hasStart = TryTimestamp("GPS_ST", out start);
            bool hasEnd = TryTimestamp("GPS_ET", out end);
            if (hasStart && hasEnd && PlausibleInterval(start, end, exposure, gpsDuration)) {
                UseTime(start + (end - start) / 2, "GPS shutter midpoint");
                return true;
            }
            if (GpsDateCards.Contains("DATE-AVG") && TryTimestamp("DATE-AVG", out stamp)) {
                UseTime(stamp, "GPS DATE-AVG");
                return true;
            }
            long taggedStart = 0, taggedEnd = 0;
            bool gpsStart = GpsDateCards.Contains("DATE-OBS") && TryTimestamp("DATE-OBS", out taggedStart);
            bool gpsEnd = GpsDateCards.Contains("DATE-OB2") && TryTimestamp("DATE-OB2", out taggedEnd);
            if (gpsStart && gpsEnd && PlausibleInterval(taggedStart, taggedEnd, exposure, gpsDuration)) {
                UseTime(taggedStart + (taggedEnd - taggedStart) / 2, "GPS DATE-OBS/DATE-OB2 midpoint");
                return true;
            }
            if (!(exposure > 0 && exposure < (DateTime.MaxValue.Ticks / (double)TimeSpan.TicksPerSecond))) return false;
            long half = (long)Math.Round(exposure * (TimeSpan.TicksPerSecond / 2.0));
            // Use a lone endpoint only. Do not guess which of two inconsistent
            // timestamps was valid.
            if (hasStart != hasEnd) {
                UseTime(hasStart ? start + half : end - half, hasStart ? "GPS_ST + exposure/2" : "GPS_ET - exposure/2");
                return true;
            }
            if (gpsStart != gpsEnd) {
                UseTime(gpsStart ? taggedStart + half : taggedEnd - half,
                    gpsStart ? "GPS DATE-OBS + exposure/2" : "GPS DATE-OB2 - exposure/2");
                return true;
            }
            return false;
        }

        void ReadTime()
        {
            double nominal = Number("EXPTIME"), actual = Number("GPS_EXPU") * 1e-6;
            bool unavailable = GpsUnavailable();
            bool gpsDuration = actual > 0 && Stats.Finite(actual);
            if (!unavailable && TryGpsTime(gpsDuration ? actual : nominal, gpsDuration)) return;

            string suffix = unavailable ? " (GPS unverified)" : "";
            long ticks;
            if (TryTimestamp("DATE-AVG", out ticks)) {
                UseTime(ticks, "DATE-AVG" + suffix);
                return;
            }
            double jd = Number("JD_UTC");
            if (jd >= 1721425.5 && jd < 5373484.5) {
                Midpoint = (jd - 2440587.5) * 86400;
                Clock = "JD_UTC" + suffix;
                return;
            }
            if (TryTimestamp("DATE-OBS", out ticks)) {
                UseTime(ticks, "DATE-OBS" + suffix);
                if (Stats.Finite(nominal) && nominal > 0) {
                    Midpoint += nominal / 2;
                    Clock = "DATE-OBS + EXPTIME/2" + suffix;
                }
                return;
            }
            throw new InvalidDataException("缺少有效的 UTC 曝光时间");
        }
    }
}
