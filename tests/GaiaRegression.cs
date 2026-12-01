using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
namespace OccultOUC {
    static class GaiaRegression {
        static int count;
        static void Check(bool value,string name) { if(!value)throw new Exception(name);count++; }
        static int Main(string[] args) {
            try { Run(args); return 0; } catch(Exception e) { Console.Error.WriteLine(e.GetType().Name+": "+e.Message);return 1; }
        }
        static void Run(string[] args) {
            string root=Path.GetFullPath(args[0]),work=Path.GetFullPath(args[1]);Directory.CreateDirectory(work);Kernels.Load(root);
            Check(GaiaBuild.Keep(-55,16.5),"inclusive filter limits");
            Check(!GaiaBuild.Keep(-55.00001,16.5) && !GaiaBuild.Keep(0,16.501),"outside filter limits");
            Check(!GaiaBuild.Keep(0,GaiaBuild.Magnitude(5731)),"missing G is excluded");
            Check(Math.Abs(GaiaBuild.Magnitude(10168)-4.437)<1e-10,"public 11 Com calibration");
            string data=Path.Combine(work,"gaia");Directory.CreateDirectory(data);var index=new uint[180*360*3];
            var stars=new[]{new[]{.0001,0.5,16.5},new[]{359.9999,.5,12.345},new[]{180.0,89.999,6.1},new[]{10.5,-55.0,15.0},new[]{.0002,.50001,16.499}};
            using(var db=File.Create(Path.Combine(data,"sky.bin")))foreach(var tile in stars.GroupBy(s=>((int)Math.Floor(s[1])+90)*360+(int)s[0])) {
                using(var ms=new MemoryStream())using(var w=new BinaryWriter(ms)) {
                    int d=tile.Key/360-90,r=tile.Key%360;
                    foreach(var s in tile.OrderBy(s=>s[0])) {w.Write((ushort)Math.Round((s[0]-r)*65535));w.Write((ushort)Math.Round((s[1]-d)*65535));w.Write((ushort)Math.Round((s[2]+5)*1000));}
                    long start=db.Position;CatalogBuild.Zlib(db,GaiaBuild.Planes(ms.ToArray()),true);
                    index[tile.Key*3]=(uint)start;index[tile.Key*3+1]=(uint)(db.Position-start);index[tile.Key*3+2]=(uint)tile.Count();
                }
            }
            using(var w=new BinaryWriter(File.Create(Path.Combine(data,"sky-index.npy")))) {
                string h="{'descr': '<u4', 'fortran_order': False, 'shape': (180, 360, 3), }".PadRight(117)+'\n';
                w.Write(new byte[]{147,78,85,77,80,89,1,0});w.Write((ushort)h.Length);w.Write(Encoding.ASCII.GetBytes(h));foreach(var v in index)w.Write(v);
            }
            Products.Json(Path.Combine(data,"manifest.json"),new{encoding="soa_delta_x_v1"});
            var seam=PlateSolution.Catalog(work,0,.5,.01,true,true);
            Check(seam.Length==9,"RA wrap includes both sides");
            Check(seam.Where((v,i)=>i%3==2).OrderBy(v=>v).Zip(new[]{12.345,16.499,16.5},(a,b)=>Math.Abs(a-b)).Max()<1e-10,"G magnitude roundtrip");
            Check(PlateSolution.Catalog(work,0,90,.01,true,true).Length==3,"north polar query");
            Check(PlateSolution.Catalog(work,10.5,-55,.01,true,true).Length==3,"declination boundary query");
            var plate=new PlateSolution {Match=new[]{0,1,-1}};PlateSolution.SetCatalogMatches(plate,seam,true);
            Check(plate.CatalogName=="GAIA_EDR3" && plate.Mag.All(double.IsNaN) && plate.GaiaG.Take(2).All(Stats.Finite) && double.IsNaN(plate.GaiaG[2]),"Gaia G never enters APASS V zero point");
            var disk=Path.Combine(data,"sky.bin");var corrupt=File.ReadAllBytes(disk);corrupt[corrupt.Length-1]^=1;File.WriteAllBytes(disk,corrupt);
            bool rejected=false;try {PlateSolution.Catalog(work,10.5,-55,.01,true,true);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"corrupted tile checksum rejected");
            if(args.Length>2) {
                var f=FieldImage.Read(args[2]);var xy=f.Sources();
                var p=PlateSolution.Fit(f,xy,Path.Combine(root,"data"),7.61905,-3.87255,1.0);
                Check(p.CatalogName=="GAIA_EDR3" && p.Match.Count(v=>v>=0)>=5,"APASS hole falls back to Gaia");
                var t=p.Pixel(7.64021326001335,-3.88076161079881);
                Check(Stats.Dist(t[0]-262,t[1]-182)<1,"independent real target agrees within one pixel");
                Check(Math.Abs(p.Scale-1)<.01 && p.Rms<.7,"real plate scale and residual");
            }
            Console.WriteLine("PASS "+count+" Gaia checks");
        }
    }
}
