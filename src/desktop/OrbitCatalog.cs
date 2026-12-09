using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OccultOUC
{
    internal sealed class FieldObject
    {
        internal double[] relativeAu;
        public string name,code;
        public double[][] world,pixel;
        public double age_days;
        public Nearby[] nearby;
    }
    internal sealed class Nearby { public int star; public double sep_arcsec; }

    internal static class OrbitCatalog
    {
        const int RecordSize=47, Batch=16384;
        internal static string Packed(string query)
        {
            int n;
            if(!int.TryParse(query,System.Globalization.NumberStyles.None,FieldImage.Inv,out n)) return query;
            const string chars="0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            if(n<100000) return n.ToString("D5");
            if(n<620000) return chars[n/10000]+(n%10000).ToString("D4");
            n-=620000; var code=new char[5];code[0]='~';
            for(int j=4;j>0;--j) {code[j]=chars[n%62];n/=62;}
            return n==0?new string(code):query;
        }
        internal static string Designation(byte[] records,int offset)
        {
            return Encoding.ASCII.GetString(records,offset,7).TrimEnd('\0');
        }
        internal static IEnumerable<string> Names(string data)
        {
            using(var file=File.OpenRead(Path.Combine(data,"names.tsv.gz")))
            using(var zip=new GZipStream(file,CompressionMode.Decompress))
            using(var reader=new StreamReader(zip,Encoding.UTF8)) {
                string line;
                while((line=reader.ReadLine())!=null) yield return line.Split('\t')[0];
            }
        }
        public static double[] PredictPointing(string data,FieldImage f,string query)
        {
            if(string.IsNullOrEmpty(query)) throw new ArgumentException("无视场定位时须指定小行星");
            return Query(data,f,null,query,null).Single().world[0];
        }
        // Only resolve a conflicting filename after an independently solved field
        // is available. Explicit user input always takes precedence.
        public static string ResolveTarget(string data,FieldImage f,PlateSolution plate,string input,out string note)
        {
            note="";
            string header=f.Card("OBJECT").Trim(),query=(input??"").Trim();
            if(query.Length>0) {
                if(header.Length>0 && header.All(char.IsDigit) && query.All(char.IsDigit) && header!=query)
                    note="FITS OBJECT 为 "+header+"，本次按输入编号 "+query+" 测光。";
                return query;
            }
            if(header.Length==0 || !header.All(char.IsDigit)) return "";
            var capture=Regex.Match(f.FileName??"",@"^(\d{1,7})[_ -]\d{3,}(?:[ ._-]|$)");
            if(!capture.Success || plate==null) return header;
            string fileId=capture.Groups[1].Value.TrimStart('0');
            if(fileId.Length==0 || fileId==header.TrimStart('0')) return header;
            string conflict="FITS OBJECT 为 "+header+"，文件名编号为 "+fileId+"。";
            bool? inHeader=InField(data,f,plate,header),inFile=InField(data,f,plate,fileId);
            if(inHeader.HasValue && inFile.HasValue && inHeader.Value!=inFile.Value) {
                string selected=inFile.Value?fileId:header;
                note=conflict+"两者中只有 "+selected+" 的星历落在已解析视场，采用此编号。";
                return selected;
            }
            note=conflict+"星历未能唯一确定目标，请填写小行星编号。";
            return null;
        }
        static bool? InField(string data,FieldImage f,PlateSolution plate,string id)
        {
            double[] sky;
            try {sky=PredictPointing(data,f,id);}
            catch(InvalidDataException) {return null;}
            double dec=sky[1]*PlateSolution.Rad,origin=plate.Dec*PlateSolution.Rad;
            if(Math.Sin(dec)*Math.Sin(origin)+Math.Cos(dec)*Math.Cos(origin)*Math.Cos((sky[0]-plate.Ra)*PlateSolution.Rad)<=0) return false;
            var p=plate.Pixel(sky[0],sky[1]);
            return p[0]>=0 && p[1]>=0 && p[0]<f.Width && p[1]<f.Height;
        }
        public static List<FieldObject> Find(string data,FieldImage f,PlateSolution plate,string query,double[] times=null)
        {
            return Query(data,f,plate,query,times);
        }
        internal static double[] GeocentricTrack(string data,string id,double mid){
            return Query(data,new FieldImage{Midpoint=mid},null,id,new[]{mid-30,mid,mid+30},true).Single().relativeAu;
        }
        static List<FieldObject> Query(string data,FieldImage f,PlateSolution plate,string query,double[] times,bool retainTrack=false)
        {
            times=times??new[]{f.Midpoint};
            double tt;
            var observer=new double[3];
            if(Kernels.observer_position(times.Average(),f.Number("GPS_LAT",f.Number("OBSLAT")),f.Number("GPS_LONG",f.Number("OBSLONG")),
                f.Number("GPS_ALT",0),out tt,observer)!=0) throw new InvalidDataException("观测时刻无效");
            var center=plate == null ? null : plate.World(plate.Cx,plate.Cy);
            double radius=plate == null ? 0 : Math.Sqrt((double)f.Width*f.Width+(double)f.Height*f.Height)*plate.Scale/7200+.16;
            var records=new SortedDictionary<int,byte[]>();
            string key=Packed(query);
            using(var reader=new BinaryReader(File.OpenRead(Path.Combine(data,"orbits.bin")))) {
                int total=checked((int)(reader.BaseStream.Length/RecordSize));
                if(reader.BaseStream.Length%RecordSize!=0) throw new InvalidDataException("MPCORB 记录长度不正确");
                var hits=new int[Batch];
                for(int offset=0;offset<total;offset+=Batch) {
                    int n=Math.Min(Batch,total-offset);
                    byte[] buf=reader.ReadBytes(n*RecordSize);
                    if(buf.Length!=n*RecordSize) throw new EndOfStreamException();
                    int count=0;
                    if(query.Length==0) count=Kernels.field_candidates(buf,n,tt,observer,center[0],center[1],radius,hits);
                    else if(key.Length<=7) {
                        for(int i=0;i<n;i++) {
                            if(buf[i*RecordSize]==key[0] && Designation(buf,i*RecordSize)==key) {hits[count++]=i;break;}
                        }
                    }
                    for(int j=0;j<count;j++) {
                        byte[] row=new byte[RecordSize]; Buffer.BlockCopy(buf,hits[j]*RecordSize,row,0,RecordSize);
                        records.Add(offset+hits[j],row);
                    }
                    if(query.Length!=0 && count>0) break;
                }
                if(query.Length!=0 && records.Count==0) {
                    int i=0;
                    foreach(string name in Names(data)) {
                        if(string.Equals(name,query,StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(Regex.Replace(name,@"^\(\d+\)\s*",""),query,StringComparison.OrdinalIgnoreCase)) {
                            reader.BaseStream.Position=(long)i*RecordSize;
                            byte[] row=reader.ReadBytes(RecordSize);
                            if(row.Length!=RecordSize) throw new InvalidDataException("MPCORB 名称索引不一致");
                            records.Add(i,row);break;
                        }
                        ++i;
                    }
                    if(records.Count==0) throw new InvalidDataException("MPCORB 中找不到此编号或名称："+query);
                }
            }
            var result=new List<FieldObject>();
            if(records.Count==0) return result;
            int index=0,last=records.Keys.Last();
            foreach(string name in Names(data)) {
                byte[] orbit;
                if(records.TryGetValue(index,out orbit)) {
                    double epoch=BitConverter.ToInt32(orbit,7)+2451544.5;
                    if(Math.Abs(epoch-tt)>3652) throw new InvalidDataException("轨道历元距离观测超过 10 年，请更新 MPCORB");
                    double[] relative,sun;
                    Ephemeris.Positions(orbit,times,f,out relative,out sun);
                    var world=Enumerable.Range(0,times.Length).Select(i=>Ephemeris.World(relative,3*i)).ToArray();
                    var pixels=plate == null ? new double[0][] : world.Select(p=>plate.Pixel(p[0],p[1])).ToArray();
                    if(query.Length!=0 || pixels.Any(xy=>xy[0]>=-5 && xy[1]>=-5 && xy[0]<f.Width+5 && xy[1]<f.Height+5))
                        result.Add(new FieldObject {relativeAu=retainTrack?relative:null,name=name,code=Designation(orbit,0),world=world,pixel=pixels,age_days=Math.Round(tt-epoch,1)});
                }
                if(index++==last) break;
            }
            if(index<=last) throw new InvalidDataException("MPCORB 名称索引不完整");
            return result;
        }
    }
}
