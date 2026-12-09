using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;

namespace OccultOUC
{
    internal static class Entry
    {
        static double Number(string s)
        {
            double d = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (double.IsNaN(d) || double.IsInfinity(d))
                throw new ArgumentException("参数必须为有限数值");
            return d;
        }

        static Dictionary<string, object> Parse(string[] args)
        {
            if (args.Length < 2)
                return null;
            var q = new Dictionary<string, object>
            {
                {
                    "r",
                    4.0
                },
                {
                    "q",
                    ""
                },
                {
                    "ra",
                    null
                },
                {
                    "dec",
                    null
                },
                {
                    "gain",
                    null
                },
                {
                    "scale",
                    null
                },
                {
                    "reference_path",
                    null
                },
                {
                    "target_pixel",
                    null
                },
                {
                    "make_report",
                    false
                },
                {
                    "max_exposure",
                    null
                },
                {
                    "live",
                    false
                },
                {
                    "replay",
                    false
                },
                {
                    "guide_pixel",
                    null
                },
                {
                    "stack_seconds",
                    0.0
                },
                {
                    "update_seconds",
                    5.0
                },
                {
                    "idle_stop",
                    null
                },
                {
                    "save_view",
                    false
                }
            };
            bool idleGiven=false;
            var paths = new List<string>();
            bool positional = false;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (positional || !arg.StartsWith("-"))
                {
                    paths.Add(arg);
                    continue;
                }

                if (arg == "--")
                {
                    positional = true;
                    continue;
                }

                int equal = arg.IndexOf('=');
                string option = equal < 0 ? arg : arg.Substring(0, equal);
                string inline = equal < 0 ? null : arg.Substring(equal + 1);
                Func<string> next = () =>
                {
                    if (inline != null)
                    {
                        var v = inline;
                        inline = null;
                        return v;
                    }

                    if (++i >= args.Length)
                        throw new ArgumentException("缺少参数 " + option);
                    return args[i];
                };
                switch (option)
                {
                    case "--mutual-config":
                        q["mutual"] = MutualConfig.Read(Path.GetFullPath(next()));
                        break;
                    case "--object":
                        q["q"] = next();
                        break;
                    case "--report":
                        q["make_report"] = true;
                        break;
                    case "--target-pixel":
                        q["target_pixel"] = new[]
                        {
                            Number(next()),
                            Number(next())
                        };
                        break;
                    case "--hot-pixels": q["hot_pixels"]=next(); break;
                    case "--ser-start-utc": case "--ser-endian": q[option.Substring(2).Replace('-', '_')]=next();break;
                    case "--ser-fps": case "--ser-exposure":
                    case "--ra":
                    case "--dec":
                    case "--radius":
                    case "--scale":
                    case "--gain":
                    case "--max-exposure":
                        string k = option.Substring(2).Replace('-', '_');
                        q[k == "radius" ? "r" : k] = Number(next());
                        break;
                    case "--live":
                        if ((bool)q["replay"])
                            throw new ArgumentException("--live 与 --replay 互斥");
                        q["live"] = true;
                        break;
                    case "--replay":
                        if ((bool)q["live"])
                            throw new ArgumentException("--live 与 --replay 互斥");
                        q["live"] = q["replay"] = true;
                        break;
                    case "--reference":
                        q["reference_path"] = Path.GetFullPath(next());
                        break;
                    case "--save-view":
                        q["save_view"] = true;
                        break;
                    case "--stack-seconds":
                    case "--update-seconds":
                    case "--idle-stop":
                        if(option=="--idle-stop")idleGiven=true;
                        q[option.Substring(2).Replace('-', '_')] = Number(next());
                        break;
                    case "--guide-pixel":
                        q["guide_pixel"] = new[]
                        {
                            Number(next()),
                            Number(next())
                        };
                        break;
                    default:
                        throw new ArgumentException("未知选项 " + option);
                }

                if (inline != null)
                    return null;
            }

            if(!idleGiven && (bool)q["live"] && !(bool)q["replay"] && !paths.Any(SerVideo.IsSer))q["idle_stop"]=10.0;
            if((double?)q["idle_stop"]==0)q["idle_stop"]=null;
            if (paths.Count != 2)
                return null;
            q["source"] = Path.GetFullPath(paths[0]);
            q["dest"] = Path.GetFullPath(paths[1]);
            if ((q["ra"] == null) != (q["dec"] == null) || (q["dec"] != null && Math.Abs((double)q["dec"]) > 90) || (double? )q["scale"] <= 0)
                throw new ArgumentException("请检查 J2000 坐标和角尺度");
            return q;
        }

        internal static void Validate(Dictionary<string, object> q)
        {
            if(q.ContainsKey("mutual") && q["mutual"]!=null) {
                var c=(MutualConfig)q["mutual"];
                if(q["gain"]!=null)c.Gain=(double)q["gain"];
                c.Validate();
                double refresh=(double)q["update_seconds"];
                if(!Stats.Finite(refresh)||refresh<=0 || (double?)q["idle_stop"]<=0 || q["idle_stop"]!=null && (bool)q["replay"])
                    throw new ArgumentException("请检查刷新间隔和空闲结束时间；回放不使用空闲结束参数。");
                return;
            }
            if ((double)q["r"] < 1.5 || (double)q["r"] > 15 || (double? )q["gain"] <= 0 || (double? )q["max_exposure"] <= 0 || (double? )q["scale"] <= 0)
                throw new ArgumentException("请检查孔径（1.5–15 px）、增益、曝光上限和角尺度");
            bool live = (bool)q["live"];
            if (live && q["reference_path"] != null)
                throw new ArgumentException("外部参考帧适用于离线序列");
            if (!live && q.ContainsKey("save_view") && (bool)q["save_view"])
                throw new ArgumentException("--save-view 仅适用于实时扫描和回放");
            if (live && ((double)q["stack_seconds"] < 0 || (double)q["update_seconds"] <= 0 || (q.ContainsKey("idle_stop") && ((double? )q["idle_stop"] <= 0 || q["idle_stop"] != null && (bool)q["replay"]))))
                throw new ArgumentException("请检查分组、刷新和空闲结束参数");
        }

        public static int Run(string[] args)
        {
            string dest = null;
            try
            {
                if (args.Length == 3 && args[0] == "--build-gaia")
                {
                    GaiaBuild.Build(args[1], args[2]);
                    return 0;
                }
                if (args.Length == 4 && args[0] == "--build-catalog")
                {
                    CatalogBuild.Build(args[1], args[2], args[3]);
                    return 0;
                }

                if (args.Length == 3 && args[0] == "--build-hg")
                {
                    CatalogBuild.BuildHG(args[1], args[2]);
                    return 0;
                }

                if (args.Length == 1 && (args[0] == "-h" || args[0] == "--help"))
                {
                    Console.WriteLine("OccultOUC.exe SOURCE DEST [--live | --replay] [--mutual-config JSON] [--reference FITS] [--object ID] [--target-pixel X Y] [--guide-pixel X Y] [--radius PX] [--ser-fps FPS] [--ser-exposure SEC] [--ser-start-utc UTC] [--ser-endian standard|little|big] [--hot-pixels DARK_MAP_CSV] [--gain E/ADU] [--ra DEG --dec DEG] [--scale ARCSEC/PX] [--max-exposure SEC] [--stack-seconds SEC] [--update-seconds SEC] [--idle-stop SEC] [--report] [--save-view]");
                    return 0;
                }

                // Keep syntax-error logs for the standard SOURCE DEST invocation, after
                // checking the destination. Error handling must never write into the input.
                if (args.Length >= 2 && !args[0].StartsWith("-") && !args[1].StartsWith("-")) {
                    ObservationPaths.CheckOutput(args[0], args[1]);
                    dest = Path.GetFullPath(args[1]);
                }
                var q = Parse(args);
                if (q == null)
                    throw new ArgumentException("需要观测路径及输出目录");
                if (dest == null) ObservationPaths.CheckOutput((string)q["source"], (string)q["dest"]);
                dest = (string)q["dest"];
                Directory.CreateDirectory(dest);
                var engine = new EngineSession();
                ConsoleCancelEventHandler cancel = (s, e) =>
                {
                    e.Cancel = true;
                    engine.Stop();
                };
                Console.CancelKeyPress += cancel;
                try
                {
                    using (var log = new StreamWriter(Path.Combine(dest, "run.log"), false, Products.Utf8))
                    {
                        log.AutoFlush = true;
                        engine.Run(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "OccultOUC.exe"), q, msg =>
                        {
                            if (msg.kind == "log" || msg.kind == "done" || msg.kind == "aperture" || msg.kind == "live_event")
                                log.WriteLine(msg.text);
                        }, false);
                    }
                }
                finally
                {
                    Console.CancelKeyPress -= cancel;
                }

                return 0;
            }
            catch (Exception e)
            {
                if (dest != null)
                    try
                    {
                        Directory.CreateDirectory(dest);
                        File.WriteAllText(Path.Combine(dest, "run-error.txt"), e.ToString());
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                Console.Error.WriteLine(e.Message);
                return 1;
            }
        }
    }
}
