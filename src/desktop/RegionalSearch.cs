using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;

namespace OccultOUC
{
    internal sealed class RegionalSearch
    {
        internal const double Radius = 10;
        static readonly ConditionalWeakTable<Dictionary<string,object>,RegionalSearch> runs =
            new ConditionalWeakTable<Dictionary<string,object>,RegionalSearch>();
        internal static RegionalSearch For(Dictionary<string,object> request) { return runs.GetOrCreateValue(request); }
        string orbitName,orbitData;
        FieldImage orbitImage;
        double[] orbitPoint;
        internal static string Target(FieldImage f,string query)
        {
            string target=(query??"").Trim();
            if(target.Length>0 && target!="*") return target;
            target=f.Card("OBJECT").Trim();
            return target.All(char.IsDigit) ? target : "";
        }
        public double[] Orbit(string data,FieldImage f,string target)
        {
            if(orbitData!=data || orbitName!=target || orbitImage==null || orbitImage.Midpoint!=f.Midpoint ||
                orbitImage.Card("GPS_LAT")!=f.Card("GPS_LAT") || orbitImage.Card("GPS_LONG")!=f.Card("GPS_LONG") ||
                orbitImage.Card("GPS_ALT")!=f.Card("GPS_ALT") || orbitImage.Card("OBSLAT")!=f.Card("OBSLAT") ||
                orbitImage.Card("OBSLONG")!=f.Card("OBSLONG")) {
                orbitPoint=OrbitCatalog.PredictPointing(data,f,target);
                orbitName=target;orbitData=data;orbitImage=f.WithPixels(null);
            }
            return orbitPoint;
        }
        string catalogData;
        double[] wideCatalog;
        double regionRa,regionDec,coverage;
        readonly bool gaia;
        RegionalSearch gaiaSearch;
        int attempts; double seconds;
        public RegionalSearch() {}
        RegionalSearch(bool useGaia) { gaia=useGaia; }
        internal int WideAttempts { get { return attempts+(gaiaSearch==null?0:gaiaSearch.attempts); } }
        internal double WideSeconds { get { return seconds+(gaiaSearch==null?0:gaiaSearch.seconds); } }

        internal PlateSolution Search(FieldImage image,double[] xy,string data,double ra,double dec,double scale,string origin,bool wide,bool relaxHeaderScale=false)
        {
            // Try both local cones before either wide search, keeping the denser
            // Gaia data bounded to a single cached cone per observation.
            var result=SearchCatalog(image,xy,data,ra,dec,scale,origin,false,relaxHeaderScale);
            if(result!=null)return result;
            if(!gaia && PlateSolution.HasGaia(data)) {
                if(gaiaSearch==null)gaiaSearch=new RegionalSearch(true);
                result=gaiaSearch.SearchCatalog(image,xy,data,ra,dec,scale,origin,false,relaxHeaderScale);
                if(result!=null)return result;
            }
            if(!wide)return null;
            result=SearchCatalog(image,xy,data,ra,dec,scale,origin,true,relaxHeaderScale);
            if(result!=null)return result;
            return gaiaSearch==null?null:gaiaSearch.SearchCatalog(image,xy,data,ra,dec,scale,origin,true,relaxHeaderScale);
        }
        PlateSolution SearchCatalog(FieldImage image,double[] xy,string data,double ra,double dec,double scale,string origin,bool wide,bool relaxHeaderScale)
        {
            bool known=scale>0 && Stats.Finite(scale);
            double lo=known?scale*.91:.25,hi=known?scale*1.09:4.0;
            double halfField=Stats.Dist(image.Width,image.Height)*hi/7200;
            if(!Stats.Finite(halfField) || halfField>8)
                throw new System.IO.InvalidDataException("预计图像半视场超过 8°，请检查输入角尺度；区域搜索半径为 10°");
            double near=Math.Min(Radius,Math.Max(.18,halfField*1.3));
            var local=PlateSolution.Catalog(data,ra,dec,near+halfField,true,gaia);
            int status;
            var result=Match(image,xy,ra,dec,near,lo,hi,local,origin,!known,out status,gaia);
            if(result!=null || status==2) return result;
            // Optical metadata is a starting estimate, not a measured scale.
            // Retry a small cone before widening the sky search. A manually
            // supplied scale remains a constraint; all five-star tests still apply.
            bool reestimate=known && relaxHeaderScale;
            if(reestimate) {
                lo=.25;hi=4;
                halfField=Stats.Dist(image.Width,image.Height)*hi/7200;
                near=Math.Min(Radius,Math.Max(.18,halfField*1.3));
                local=PlateSolution.Catalog(data,ra,dec,near+halfField,true,gaia);
                result=Match(image,xy,ra,dec,near,lo,hi,local,origin,true,out status,gaia);
                if(result!=null) {result.HeaderScaleHint=scale;return result;}
                if(status==2) return null;
            }
            if(!wide || near>=Radius) return null;
            // Keep one cone per observation. A little extra border permits reuse
            // as the target moves. Candidate field centers are still cut at 10 deg.
            double wanted=Radius+halfField;
            var timer=Stopwatch.StartNew();
            double offset=Math.Abs(dec-regionDec)+Math.Abs((ra-regionRa+540)%360-180);
            if(wideCatalog==null || catalogData!=data || offset+wanted>coverage) {
                wideCatalog=PlateSolution.Catalog(data,ra,dec,wanted+.10,true,gaia);
                coverage=wanted+.10;regionRa=ra;regionDec=dec;catalogData=data;
            }
            result=Match(image,xy,ra,dec,Radius,lo,hi,wideCatalog,origin,!known||reestimate,out status,gaia);
            if(result!=null && reestimate) result.HeaderScaleHint=scale;
            attempts++;seconds+=timer.Elapsed.TotalSeconds;
            return result;
        }

        internal static PlateSolution Match(FieldImage f,double[] xy,double ra,double dec,double radius,double lo,double hi,
            double[] catalog,string origin,bool inferred,out int status,bool gaia=false)
        {
            var center=new double[2];
            var fit=new PlateSolution {Cx=(f.Width-1)*.5,Cy=(f.Height-1)*.5,SeedOrigin=origin,InferredScale=inferred,
                SearchRadius=radius,PatternVerified=true,Match=new int[xy.Length/2]};
            status=Kernels.solve_region(xy,fit.Match.Length,catalog,catalog.Length/3,f.Width,f.Height,ra,dec,radius,lo,hi,
                center,fit.Mat,fit.Match,out fit.Rms);
            if(status<0) throw new System.IO.InvalidDataException("区域星图匹配内核执行失败");
            if(status!=0) return null;
            fit.Ra=center[0];fit.Dec=center[1];
            fit.Scale=Math.Sqrt(Math.Abs(fit.Mat[0]*fit.Mat[3]-fit.Mat[1]*fit.Mat[2]));
            PlateSolution.SetCatalogMatches(fit,catalog,gaia);
            return fit;
        }
    }
}
