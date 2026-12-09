using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OccultOUC {
    internal static partial class Kernels {
        [DllImport(Photo)] internal static extern int measure_apertures_v2(float[] f,int w,int h,double[] xy,UIntPtr n,
            double r,double gain,double sat,int mask,[Out] double[] flux,[Out] double[] error,[Out] byte[] flags,
            long[] bad,int nbad,double[] stars,int nstars,double dx,double dy,[Out] double[] diag);
        [DllImport(Photo)] internal static extern int measure_target_frame_v2(float[] f,int w,int h,double[] xy,double[] baseline,
            int n,double dx,double dy,double r,double gain,double sat,int mask,[Out] double[] values,[Out] double[] common,
            long[] bad,int nbad,double[] stars,int nstars,[Out] double[] diag);
    }
    internal static class RoiEvidence {
        public const int Stride=12;
        public static readonly long[] Empty=new long[0];
        public static long[] Map(Dictionary<string,object> q) {
            object value;
            if(q.TryGetValue("hot_pixel_cache",out value))return (long[])value;
            if (!q.TryGetValue("hot_pixels",out value) || value==null) return Empty;
            if (value is long[]) return (long[])value;
            string path=(string)value;
            if(string.IsNullOrWhiteSpace(path)) return Empty;
            var map=new SortedSet<long>();
            foreach(var line in File.ReadLines(path)) {
                string s=line.Trim(); if(s.Length==0 || s.StartsWith("#")) continue;
                string[] cols=s.Split(','); int x,y;
                if(cols.Length!=2 || !int.TryParse(cols[0],out x) || !int.TryParse(cols[1],out y) || x<0 || y<0)
                    throw new InvalidDataException("暗场坏点表每行需要从零起算的 x,y");
                map.Add(((long)y<<32)|(uint)x);
                if(map.Count>4096) throw new InvalidDataException("暗场坏点表超过 4096 点");
            }
            var result=map.ToArray(); q["hot_pixel_cache"]=result;return result;
        }
        public static object Settings(Dictionary<string,object> q) {
            int count=Map(q).Length;object source;q.TryGetValue("hot_pixels",out source);
            return new {enabled=count>0,certified_points=count,dark_map=count>0?source as string:null};
        }
        public const string HotColumns="hot_suspects,hot_corrected,hot_delta_ADU,hot_quality";
        public static string HotCsv(double[] d,int star) {
            int k=star*Stride;
            if(d==null||!Stats.Finite(d[k+8]))return ",,,";
            string flag=d[k+11]==2?"MULTIPLE_RETAINED":d[k+11]==1?"PROTECTED_OR_UNCERTIFIED":d[k+9]>0?"CORRECTED":"";
            return SingleFrame.Csv(d[k+8],d[k+9],d[k+10].ToString("G9",FieldImage.Inv),flag);
        }
        public static string PackStar(double[] d,int i) {
            var star=new double[Stride];Array.Copy(d,i*Stride,star,0,Stride);return Pack(star);
        }
        public static string Pack(double[] d) {
            if(d==null) return "";
            var bytes=new byte[d.Length*sizeof(float)];
            var values=Array.ConvertAll(d,v=>(float)v);
            Buffer.BlockCopy(values,0,bytes,0,bytes.Length);
            return Convert.ToBase64String(bytes);
        }
        public static double[] Unpack(string s) {
            if(string.IsNullOrEmpty(s)||s.Length>9*Stride*4*4/3) return null;
            byte[] b;try{b=Convert.FromBase64String(s);}catch(FormatException){return null;}
            if(b.Length% (Stride*4)!=0 || b.Length>9*Stride*4) return null;
            var v=new float[b.Length/4];Buffer.BlockCopy(b,0,v,0,b.Length);
            return Array.ConvertAll(v,x=>(double)x);
        }
    }
}
