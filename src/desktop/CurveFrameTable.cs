using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace OccultOUC {
    // Each query opens a fresh snapshot so atomic backfill replacements are visible.
    // Binary search uses byte offsets at line boundaries; no per-frame index is retained.
    internal sealed class CurveFrameTable : IDisposable {
        static readonly System.Threading.ReaderWriterLockSlim publication=new System.Threading.ReaderWriterLockSlim();
        internal static void Replace(string temp,string path){
            Publish(()=>Products.Replace(temp,path));
        }
        internal static void Publish(Action change){
            publication.EnterWriteLock();
            try{change();}finally{publication.ExitWriteLock();}
        }
        readonly FileStream file;
        readonly long first,limit;
        readonly Dictionary<string,int> columns=new Dictionary<string,int>();
        readonly string source;
        readonly double radius;
        readonly double[] reference;
        public double Start=double.NaN,End=double.NaN;
        string Cell(string[] cells,string name){
            int i;return columns.TryGetValue(name,out i)&&i<cells.Length?cells[i]:"";
        }
        double Number(string[] cells,string name){
            double v;return double.TryParse(Cell(cells,name),System.Globalization.NumberStyles.Float,FieldImage.Inv,out v)?v:double.NaN;
        }
        public CurveFrameTable(string path,string source,double radius,double[] reference=null){
            this.source=source;this.radius=radius;this.reference=reference;
            publication.EnterReadLock();
            try {
                file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                length=file.Length;
                // Ignore an unfinished append, including a partial UTF-8 code point.
                limit=LineStart(length,0);cursor=0;
                string[] names=CurveAnalysis.Split(Line().TrimStart('\uFEFF'));
                for(int i=0;i<names.Length;i++)columns[names[i]]=i;
                first=cursor;
                if(first>=limit)return;
                var a=Parse(Line(),false);cursor=LineStart(limit-1,first);
                var b=Parse(Line(),false);
                Start=a.Mid-a.Seconds/2;End=b.Mid+b.Seconds/2;
            } catch {if(file!=null)file.Dispose();publication.ExitReadLock();throw;}
        }
        readonly long length;
        readonly byte[] page=new byte[8192];
        readonly MemoryStream bytes=new MemoryStream(1024);
        long pageStart=-8192,cursor;int pageSize;
        int Offset(long position){
            if(position<pageStart||position>=pageStart+pageSize){
                pageStart=position-position%page.Length;file.Position=pageStart;
                pageSize=0;int need=(int)Math.Min(page.Length,length-pageStart);
                while(pageSize<need){int got=file.Read(page,pageSize,need-pageSize);
                    if(got==0)throw new EndOfStreamException("逐帧表在读取期间发生变化");pageSize+=got;}
            }
            return (int)(position-pageStart);
        }
        long LineStart(long position,long minimum){
            while(position>minimum){int i=Offset(position-1);if(page[i]==10)break;position--;}
            return position;
        }
        string Line(){
            bytes.SetLength(0);
            while(cursor<limit){
                int i=Offset(cursor),available=(int)Math.Min(pageSize-i,limit-cursor);
                int newline=Array.IndexOf(page,(byte)10,i,available);
                int take=newline<0?available:newline-i;bytes.Write(page,i,take);cursor+=take;
                if(newline>=0){cursor++;break;}
            }
            int count=(int)bytes.Length;byte[] line=bytes.GetBuffer();
            if(count>0&&line[count-1]==13)count--;
            return Encoding.UTF8.GetString(line,0,count);
        }
        LightPoint Parse(string line,bool details){
            var c=CurveAnalysis.Split(line);string name=Cell(c,"file");
            var p=new LightPoint{Mid=FieldImage.Unix(Cell(c,"mid_UTC")),Seconds=Number(c,"exposure_s"),Raw=Number(c,"target_ADU"),
                Noise=Number(c,columns.ContainsKey("target_noise_ADU")?"target_noise_ADU":"aperture_noise_ADU"),
                RelativeError=Number(c,"target_aperture_error_relative"),Relative=Number(c,"relative_flux"),Quality=Cell(c,"quality"),X=Number(c,"target_x_px"),Y=Number(c,"target_y_px"),
                Radius=columns.ContainsKey("radius_px")?Number(c,"radius_px"):radius};
            double basis=Number(c,"photometry_basis_window");if(Stats.Finite(basis))p.Basis=(int)basis;
            if(!Stats.Finite(p.Seconds)||p.Seconds<=0)p.Seconds=0;
            long ticks;
            if(long.TryParse(Cell(c,"ser_ticks_utc"),out ticks)&&ticks>0) p.Mid=SerFrame.Unix(ticks);
            if(!details)return p;
            if(SerVideo.IsSer(source)){
                int index,order;long stamp;
                if(int.TryParse(Cell(c,"ser_frame"),out index)&&index>=0 && long.TryParse(Cell(c,"ser_file_stamp"),out stamp)&&ticks>0&&ticks<=DateTime.MaxValue.Ticks && int.TryParse(Cell(c,"ser_little_endian"),out order)&&(order==0||order==1)){
                    p.SerFrame=new SerFrame{Source=source,Index=index,Ticks=ticks,Little=order,SourceStamp=stamp};p.File=source;
                }
            }else if(name.Length>0&&Path.GetFileName(name)==name&&!string.IsNullOrEmpty(source))
                p.File=OfflineSequence.IsFits(source)?(Path.GetFileName(source).Equals(name,StringComparison.OrdinalIgnoreCase)?source:null):Path.Combine(source,name);
            if(!columns.ContainsKey("target_x_px")&&p.Quality!="TRACK_LOST"&&p.Quality!="READ_ERROR"){
                var d=RoiEvidence.Unpack(Cell(c,"roi_v2"));
                if(d!=null){p.X=d[0];p.Y=d[1];}
                else if(reference!=null){p.X=reference[0]+Number(c,"dx_px");p.Y=reference[1]+Number(c,"dy_px");}
            }
            return p;
        }
        // Find the first exposure whose right edge reaches the requested UTC.
        void Seek(double utc){
            long lo=first,hi=limit;
            while(hi-lo>4096){
                long mid=lo+(hi-lo)/2;cursor=mid;Line();
                if(cursor>=hi){hi=mid;continue;}
                var p=Parse(Line(),false);
                if(p.Mid+p.Seconds/2<utc)lo=cursor;else hi=mid;
            }
            cursor=lo;
        }
        public IEnumerable<LightPoint> Range(double from,double to,bool details=true){
            Seek(from);
            while(cursor<limit){
                var p=Parse(Line(),details);if(p.Mid-p.Seconds/2>to)yield break;
                if(p.Mid+p.Seconds/2>=from)yield return p;
            }
        }
        public LightPoint? Select(double utc){
            LightPoint? best=null;foreach(var p in Range(utc,utc))
                if(!best.HasValue||Math.Abs(p.Mid-utc)<Math.Abs(best.Value.Mid-utc))best=p;
            return best;
        }
        public void Dispose(){file.Dispose();bytes.Dispose();publication.ExitReadLock();}
    }
}
