using System;
using System.Globalization;
using System.IO;
using System.Net;

namespace OccultOUC
{
    internal sealed class FeedbackGaia
    {
        internal const int TimeoutMs = 15000;
        public string Id, Ruwe;

        internal static FeedbackGaia Read(TextReader reader)
        {
            var header = CurveAnalysis.Split((reader.ReadLine() ?? "").TrimStart('\uFEFF').ToLowerInvariant());
            int id = Array.IndexOf(header, "source_id"), ruwe = Array.IndexOf(header, "ruwe");
            if (id < 0 || ruwe < 0) return null;
            string line = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) return null;
            var cells = CurveAnalysis.Split(line);
            long number;
            if (cells.Length != header.Length || !long.TryParse(cells[id], NumberStyles.None, FieldImage.Inv, out number) || number <= 0)
                return null;
            while ((line = reader.ReadLine()) != null) if (line.Trim().Length != 0) return null;
            double quality;
            return new FeedbackGaia { Id=cells[id], Ruwe=double.TryParse(cells[ruwe], NumberStyles.Float, FieldImage.Inv, out quality) &&
                Stats.Finite(quality) && quality > 0 ? quality.ToString("G", FieldImage.Inv) : "" };
        }

        public static FeedbackGaia Lookup(double[] sky)
        {
            if (sky == null || sky.Length != 2 || !(sky[0] >= 0 && sky[0] < 360 && Math.Abs(sky[1]) <= 90)) return null;
            string query = string.Format(FieldImage.Inv,
                "SELECT TOP 2 source_id, ruwe FROM gaiadr3.gaia_source WHERE 1=CONTAINS(POINT('ICRS',ra,dec),CIRCLE('ICRS',{0:F9},{1:F9},{2:F10}))",
                sky[0], sky[1], 2.0/3600);
            const string tap = "https://gea.esac.esa.int/tap-server/tap/sync?REQUEST=doQuery&LANG=ADQL&FORMAT=csv&QUERY=";
            try {
                if (ServicePointManager.SecurityProtocol != 0)
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var request = (HttpWebRequest)WebRequest.Create(tap + Uri.EscapeDataString(query));
                request.Timeout = request.ReadWriteTimeout = TimeoutMs;
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                    return Read(reader);
            } catch (WebException) { return null; }
              catch (IOException) { return null; }
              catch (System.Security.SecurityException) { return null; }
              catch (NotSupportedException) { return null; }
        }
    }
}
