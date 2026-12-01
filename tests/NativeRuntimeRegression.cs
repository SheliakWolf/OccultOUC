using System;
using System.IO;
using System.Reflection;
using System.Diagnostics;
namespace OccultOUC {
    static class NativeRuntimeRegression {
        static int checks;
        static void Assert(bool v,string message) { if(!v)throw new Exception(message);checks++; }
        static string Probe(string options,bool ok) {
            var si=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,options) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
            using(var process=Process.Start(si)) {
                string text=process.StandardOutput.ReadToEnd()+process.StandardError.ReadToEnd();
                if(!process.WaitForExit(10000)){process.Kill();throw new TimeoutException();}
                Assert((process.ExitCode==0)==ok,"probe exit: "+text);return text;
            }
        }
        static string Q(string s) { return "\""+s+"\""; }
        static int Main(string[] args) {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            try {
                if(args[0]=="--probe") { Console.WriteLine("exports="+NativeRuntime.Verify(args[1],typeof(Kernels).Assembly));return 0; }
                if(args[0]=="--retry") {
                    try {NativeRuntime.Verify(args[1],typeof(Kernels).Assembly);}catch(IOException){}
                    Console.WriteLine("retry="+NativeRuntime.Verify(args[2],typeof(Kernels).Assembly));return 0;
                }
                if(args[0]=="--conflict") {
                    NativeRuntime.Verify(args[1],typeof(Kernels).Assembly,true);
                    NativeRuntime.Verify(args[2],typeof(Kernels).Assembly,true);return 0;
                }
                string root=Path.GetFullPath(args[0]),work=Path.GetFullPath(args[1]);Directory.CreateDirectory(work);
                string missing=Path.Combine(work,"missing"),alternate=Path.Combine(work,"alternate");
                Directory.CreateDirectory(missing);Directory.CreateDirectory(alternate);
                foreach(string name in new[]{"OccultAstro.dll","OccultPhotometry.dll"})File.Copy(Path.Combine(root,name),Path.Combine(alternate,name));
                Assert(Probe("--probe "+Q(root),true).Contains("exports="),"compatible exports");
                Assert(Probe("--probe "+Q(missing),false).Contains("OccultAstro.dll"),"missing DLL identifies file");
                Assert(Probe("--conflict "+Q(root)+" "+Q(alternate),false).Contains("其他目录"),"in-process mixed locations rejected");
                if(args.Length>2) {
                    File.Copy(args[2],Path.Combine(alternate,"OccultAstro.dll"),true);
                    string report=Probe("--probe "+Q(alternate),false);
                    Assert(report.Contains("refine_frame_wcs") && report.Contains(alternate) && report.Contains("不配套"),"old WCS DLL gives actionable error");
                    Assert(Probe("--retry "+Q(alternate)+" "+Q(root),true).Contains("retry="),"failed check releases handles");
                }
                Console.WriteLine("PASS "+checks+" native runtime checks");return 0;
            }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
        }
    }
}
