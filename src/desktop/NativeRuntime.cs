using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace OccultOUC
{
    internal static class NativeRuntime
    {
        [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint GetModuleFileNameW(IntPtr module,StringBuilder name,int capacity);
        [DllImport("kernel32",CharSet=CharSet.Ansi,ExactSpelling=true)]
        static extern IntPtr GetProcAddress(IntPtr module,string name);
        [DllImport("kernel32",ExactSpelling=true)]
        static extern bool FreeLibrary(IntPtr module);

        static string ModulePath(IntPtr module)
        {
            var path=new StringBuilder(32768);
            if(GetModuleFileNameW(module,path,path.Capacity)==0)throw new IOException("无法核对已加载的计算模块路径。");
            return Path.GetFullPath(path.ToString());
        }

        // Share this check between the application and packager. Discover required
        // exports from the actual executable, so future P/Invokes cannot be omitted.
        internal static int Verify(string root,Assembly application,bool keepLoaded=false)
        {
            var handles=new List<IntPtr>();bool success=false;int checkedExports=0;
            try {
                var imports=application.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic))
                    .Select(m=>new {Method=m,Import=(DllImportAttribute)Attribute.GetCustomAttribute(m,typeof(DllImportAttribute))})
                    .Where(v=>v.Import!=null).ToArray();
                foreach(string name in new[]{"OccultAstro.dll","OccultPhotometry.dll"}) {
                    string expected=Path.GetFullPath(Path.Combine(root,name));
                    var prior=GetModuleHandleW(name);
                    if(prior!=IntPtr.Zero && !string.Equals(ModulePath(prior),expected,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("当前进程已加载其他目录的 "+name+"："+ModulePath(prior)+"。请关闭程序后，从完整的新版本目录重新启动。");
                    if(!File.Exists(expected))throw new IOException("缺少计算模块："+expected+"。请完整解压发行包，保留 EXE 与 DLL 在同一目录。");
                    var handle=LoadLibraryW(expected);
                    if(handle==IntPtr.Zero)throw new IOException("无法加载计算模块："+expected+"。请使用配套的 Windows x64 发行包。Windows 错误 "+Marshal.GetLastWin32Error());
                    handles.Add(handle);
                    if(!string.Equals(ModulePath(handle),expected,StringComparison.OrdinalIgnoreCase))throw new IOException("计算模块加载路径与当前程序目录不一致："+ModulePath(handle));
                    var names=imports.Where(v=>string.Equals(v.Import.Value,name,StringComparison.OrdinalIgnoreCase))
                        .Select(v=>string.IsNullOrEmpty(v.Import.EntryPoint)?v.Method.Name:v.Import.EntryPoint).Distinct().OrderBy(v=>v).ToArray();
                    if(names.Length==0)throw new InvalidDataException("程序未声明 "+name+" 的调用接口，无法核对发行版。");
                    var missing=names.Where(entry=>GetProcAddress(handle,entry)==IntPtr.Zero).ToArray();
                    if(missing.Length>0)throw new IOException("程序与计算模块版本不配套："+expected+" 缺少接口 "+string.Join(", ",missing)+"。请关闭程序，完整解压同一版本发行包；不要只替换 EXE。");
                    checkedExports+=names.Length;
                }
                success=true;return checkedExports;
            }
            finally {
                if(!keepLoaded || !success)foreach(var handle in handles)FreeLibrary(handle);
            }
        }
    }
}
