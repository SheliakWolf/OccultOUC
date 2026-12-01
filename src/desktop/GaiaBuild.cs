using System;
using System.IO;
using System.Text;
using System.Diagnostics;
namespace OccultOUC {
    // Tycho's local ten-byte EDR3 subset, not the original 52-byte GRAPPA3E format.
    internal static class GaiaBuild {
        internal static double Magnitude(ushort encoded) { return encoded==5731 ? double.NaN : (encoded-5731)*.001; }
        internal static bool Keep(double dec,double g) { return dec>=-55 && dec<=90 && Stats.Finite(g) && g<=16.5 && g>=-5; }
        internal static byte[] Planes(byte[] rows) {
            int n=rows.Length/6,previous=0;var output=new byte[rows.Length];
            for(int i=0;i<n;i++) {
                int x=BitConverter.ToUInt16(rows,6*i),dx=(x-previous)&65535;previous=x;
                output[i]=(byte)dx;output[n+i]=(byte)(dx>>8);
                for(int c=2;c<6;c++)output[c*n+i]=rows[6*i+c];
            }
            return output;
        }
        public static void Build(string source,string output) {
            if(Directory.Exists(output))throw new IOException("请选择新的 Gaia 输出目录");
            string temp=output+".partial";Directory.CreateDirectory(temp);
            var index=new uint[180*360*3];long count=0,read=0;int tiles=0;var clock=Stopwatch.StartNew();
            using(var db=File.Create(Path.Combine(temp,"sky.bin"))) {
                for(int d=-55;d<90;d++) {
                    string folder=Path.Combine(source,"de_"+(d<0?"S"+(-d-1).ToString("D3"):"N"+d.ToString("D3")));
                    for(int ra=0;ra<360;ra++) {
                        string path=Path.Combine(folder,"ra_"+ra.ToString("D3"));
                        byte[] input=File.ReadAllBytes(path);
                        if(input.Length%10!=0)throw new InvalidDataException("Gaia 记录长度错误："+path);
                        using(var packed=new MemoryStream())using(var writer=new BinaryWriter(packed)) {
                            for(int i=0;i<input.Length;i+=10) {
                                read++;double g=Magnitude(BitConverter.ToUInt16(input,i));
                                if(!Stats.Finite(g) || g>16.5 || g< -5)continue;
                                double x=(BitConverter.ToUInt32(input,i+6)-91300.0)/1e7,y=(BitConverter.ToInt32(input,i+2)-88200.0)/1e7;
                                if(x<ra-1e-5 || x>ra+1+1e-5 || y<d-1e-5 || y>d+1+1e-5)throw new InvalidDataException("Gaia 坐标与分区不符："+path);
                                if(!Keep(y,g))continue;
                                writer.Write((ushort)Math.Max(0,Math.Min(65535,Math.Round((x-ra)*65535))));
                                writer.Write((ushort)Math.Max(0,Math.Min(65535,Math.Round((y-d)*65535))));
                                // Store millimagnitudes with +5 mag bias, preserving the input cut precision.
                                writer.Write((ushort)Math.Round((g+5)*1000));count++;
                            }
                            if(packed.Length==0)continue;
                            int k=((d+90)*360+ra)*3;long offset=db.Position;
                            CatalogBuild.Zlib(db,Planes(packed.ToArray()),true);
                            index[k]=checked((uint)offset);index[k+1]=checked((uint)(db.Position-offset));index[k+2]=(uint)(packed.Length/6);tiles++;
                        }
                    }
                    if(d%5==0)Console.WriteLine("Dec "+d+": "+count+" stars, "+clock.Elapsed.TotalSeconds.ToString("F1")+" s");
                }
            }
            using(var writer=new BinaryWriter(File.Create(Path.Combine(temp,"sky-index.npy")))) {
                string header="{'descr': '<u4', 'fortran_order': False, 'shape': (180, 360, 3), }".PadRight(117)+'\n';
                writer.Write(new byte[]{147,78,85,77,80,89,1,0});writer.Write((ushort)header.Length);writer.Write(Encoding.ASCII.GetBytes(header));
                foreach(uint value in index)writer.Write(value);
            }
            Products.Json(Path.Combine(temp,"manifest.json"),new {catalog="Gaia EDR3 / local Tycho compact subset",band="G",min_dec_deg=-55,max_g=16.5,
                stars=count,source_records_read=read,tiles=tiles,reference_epoch=2016.0,proper_motion_available=false,
                position_quantization_arcsec=3600.0/65535,encoding="soa_delta_x_v1",magnitude_encoding="uint16: (G+5)*1000",source_g_offset=5731,
                sky_sha256=CatalogBuild.Hash(Path.Combine(temp,"sky.bin")),index_sha256=CatalogBuild.Hash(Path.Combine(temp,"sky-index.npy"))});
            Directory.Move(temp,output);Console.WriteLine("Gaia built: "+count+" stars, "+new FileInfo(Path.Combine(output,"sky.bin")).Length+" bytes");
        }
    }
}
