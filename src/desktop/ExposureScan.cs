using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;

namespace OccultOUC
{
    // Private disk-backed index. Windows supplies SQLite; no managed provider or external runtime is required.
    internal sealed class TempIndex : IDisposable
    {
        const string Dll = "winsqlite3.dll";
        [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int sqlite3_open16(string file, out IntPtr db);
        [DllImport(Dll)]
        static extern int sqlite3_close(IntPtr db);
        [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr stmt, IntPtr tail);
        [DllImport(Dll)]
        static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Dll)]
        static extern int sqlite3_reset(IntPtr stmt);
        [DllImport(Dll)]
        static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Dll)]
        static extern int sqlite3_bind_double(IntPtr stmt, int index, double value);
        [DllImport(Dll)]
        static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
        [DllImport(Dll)]
        static extern int sqlite3_bind_null(IntPtr stmt, int index);
        [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int sqlite3_bind_text16(IntPtr stmt, int index, string value, int length, IntPtr destructor);
        [DllImport(Dll)]
        static extern int sqlite3_column_type(IntPtr stmt, int index);
        [DllImport(Dll)]
        static extern int sqlite3_column_count(IntPtr stmt);
        [DllImport(Dll)]
        static extern double sqlite3_column_double(IntPtr stmt, int index);
        [DllImport(Dll)]
        static extern long sqlite3_column_int64(IntPtr stmt, int index);
        [DllImport(Dll)]
        static extern IntPtr sqlite3_column_text16(IntPtr stmt, int index);
        [DllImport(Dll)]
        static extern IntPtr sqlite3_errmsg16(IntPtr db);
        IntPtr db;
        readonly Dictionary<string, IntPtr> statements = new Dictionary<string, IntPtr>();
        public TempIndex()
        {
            Check(sqlite3_open16("", out db));
            Run("PRAGMA journal_mode=OFF");
            Run("PRAGMA synchronous=OFF");
            Run("PRAGMA cache_size=-2048");
            Run("PRAGMA temp_store=FILE");
            Run("BEGIN");
        }

        void Check(int code)
        {
            if (code != 0)
                throw new IOException("临时索引：" + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
        }

        IntPtr Bind(string sql, object[] args)
        {
            IntPtr stmt;
            if (!statements.TryGetValue(sql, out stmt))
            {
                Check(sqlite3_prepare16_v2(db, sql, -1, out stmt, IntPtr.Zero));
                statements.Add(sql, stmt);
            }

            for (int i = 0; i < args.Length; i++)
            {
                var v = args[i];
                int k = i + 1;
                Check(v == null ? sqlite3_bind_null(stmt, k) : v is string ? sqlite3_bind_text16(stmt, k, (string)v, -1, new IntPtr(-1)) : v is double ? sqlite3_bind_double(stmt, k, (double)v) : sqlite3_bind_int64(stmt, k, Convert.ToInt64(v)));
            }

            return stmt;
        }

        public void Run(string sql, params object[] args)
        {
            var stmt = Bind(sql, args);
            try
            {
                int r;
                do
                {
                    r = sqlite3_step(stmt);
                }
                while (r == 100);
                if (r != 101)
                    Check(r);
            }
            finally
            {
                sqlite3_reset(stmt);
            }
        }

        public List<object[]> Fetch(string sql, params object[] args)
        {
            var stmt = Bind(sql, args);
            var rows = new List<object[]>();
            try
            {
                int code;
                while ((code = sqlite3_step(stmt)) == 100)
                {
                    var row = new object[sqlite3_column_count(stmt)];
                    for (int i = 0; i < row.Length; i++)
                    {
                        switch (sqlite3_column_type(stmt, i))
                        {
                            case 1:
                                row[i] = sqlite3_column_int64(stmt, i);
                                break;
                            case 2:
                                row[i] = sqlite3_column_double(stmt, i);
                                break;
                            case 3:
                                row[i] = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, i));
                                break;
                        }
                    }

                    rows.Add(row);
                }

                if (code != 101)
                    Check(code);
            }
            finally
            {
                sqlite3_reset(stmt);
            }

            return rows;
        }

        public void Dispose()
        {
            foreach (var s in statements.Values)
                sqlite3_finalize(s);
            statements.Clear();
            if (db != IntPtr.Zero)
                sqlite3_close(db);
            db = IntPtr.Zero;
        }
    }

    internal static class ExposureScan
    {
        public static void Run(string source, bool replay, double? idle, CancellationToken stop, Action<Exposure, FieldImage> accept, Action tick, Action<string> log, Func<string, FieldImage, bool> include = null, RunProgress progress = null, Action<float[],bool> review = null, SerVideo video=null)
        {
            if(video!=null){video.Scan(stop,accept,progress);return;}
            if (!Directory.Exists(source))
                throw new DirectoryNotFoundException("实时扫描需要目录：" + source);
            const double poll = .25, grace = 1.5;
            double settle = idle.HasValue ? Math.Min(.5, idle.Value / 2) : .5;
            var timer = Stopwatch.StartNew();
            double activity = 0, last = double.NegativeInfinity, audit = -60;
            var names = new ConcurrentQueue<string>();
            int overflow = 0;
            FileSystemWatcher watcher = null;
            if (!replay)
            {
                try
                {
                    watcher = new FileSystemWatcher(source)
                    {
                        NotifyFilter = NotifyFilters.FileName,
                        InternalBufferSize = 32768
                    };
                    Action<string> notify = p =>
                    {
                        if (!OfflineSequence.IsFits(p))
                            return;
                        if (names.Count < 8192)
                            names.Enqueue(p);
                        else
                            Interlocked.Exchange(ref overflow, 1);
                    };
                    watcher.Created += (s, e) => notify(e.FullPath);
                    watcher.Renamed += (s, e) => notify(e.FullPath);
                    watcher.Error += (s, e) => Interlocked.Exchange(ref overflow, 1);
                    watcher.EnableRaisingEvents = true;
                }
                catch (IOException)
                {
                    if (watcher != null)
                        watcher.Dispose();
                    watcher = null;
                }
            }

            using (watcher)
            using (var db = new TempIndex())
            {
                db.Run("CREATE TABLE input(path TEXT PRIMARY KEY,size INTEGER,stamp INTEGER,first REAL,changed REAL,mid REAL,ready INTEGER,done INTEGER,error TEXT,notified INTEGER,readable INTEGER) WITHOUT ROWID");
                db.Run("CREATE INDEX pending ON input(done,ready,mid,path)");
                float[] pixels = null, previousPixels = null;
                bool finishing = false;
                long handled = 0;
                bool received = false;
                Action<string, double> inspect = (path, now) =>
                {
                    if (stop.IsCancellationRequested && !finishing)
                        return;
                    var prior = db.Fetch("SELECT done,size,stamp,ready,first,changed,readable FROM input WHERE path=?", path);
                    if (prior.Count > 0 && (long)prior[0][0] != 0)
                        return;
                    long size = -1, stamp = -1;
                    string err = "";
                    double? mid = null;
                    bool ready = false;
                    try
                    {
                        var fi = new FileInfo(path);
                        if (!fi.Exists)
                        {
                            db.Run("DELETE FROM input WHERE path=? AND done=0", path);
                            return;
                        }

                        size = fi.Length;
                        stamp = fi.LastWriteTimeUtc.Ticks;
                        if (prior.Count > 0 && (long)prior[0][1] == size && (long)prior[0][2] == stamp && (long)prior[0][3] == 1)
                            return;
                        var f = FieldImage.Read(path, true, null, true);
                        mid = f.Midpoint;
                        double exposure = f.Number("EXPTIME");
                        ready = f.Complete && Stats.Finite(f.Midpoint) && Stats.Finite(exposure) && exposure > 0;
                        if (ready && include != null && !include(path, f))
                            return;
                        if (!ready)
                            err = "曝光尚未写完或缺少曝光时间";
                    }
                    catch (Exception ex)
                    {
                        if (!FileError(ex))
                            throw;
                        err = ex.Message;
                    }

                    bool changed = prior.Count == 0 || (long)prior[0][1] != size || (long)prior[0][2] != stamp;
                    if (changed)
                        activity = now;
                    long? readable=ready ? (long?)(!changed && prior.Count>0 && prior[0][6]!=null ?
                        (long)prior[0][6] : Stopwatch.GetTimestamp()) : null;
                    if (prior.Count == 0)
                        db.Run("INSERT INTO input VALUES(?,?,?,?,?,?,?,0,?,0,?)", path, size, stamp, now, now, mid, ready ? 1 : 0, err,readable);
                    else
                        db.Run("UPDATE input SET size=?,stamp=?,changed=?,mid=?,ready=?,error=?,readable=?,notified=CASE WHEN ?=1 THEN 0 ELSE notified END WHERE path=?", size, stamp, changed ? now : (double)prior[0][5], mid, ready ? 1 : 0, err,readable, changed ? 1 : 0, path);
                };
                while (!replay || !stop.IsCancellationRequested)
                {
                    // On a live stop take one final inventory. Process complete files
                    // in shutter order, including the last writes in the settle interval.
                    finishing = !replay && stop.IsCancellationRequested;
                    bool finalPass = replay || finishing;
                    if (finishing && watcher != null) watcher.EnableRaisingEvents = false;
                    double scanned = timer.Elapsed.TotalSeconds;
                    if (finishing || scanned - audit >= 60 || watcher == null || Interlocked.Exchange(ref overflow, 0) != 0)
                    {
                        long inspected = 0;
                        if (progress != null) progress.Stage("正在扫描 FITS 文件头");
                        foreach (string p in Directory.EnumerateFiles(source))
                        {
                            if (stop.IsCancellationRequested && !finishing)
                                break;
                            if (OfflineSequence.IsFits(p)) {
                                inspect(p, scanned);
                                if (progress != null) progress.Stage("正在扫描 FITS 文件头", ++inspected);
                            }
                        }

                        audit = scanned;
                    }

                    string name;
                    while (names.TryDequeue(out name))
                        inspect(name, scanned);
                    string cursor = "";
                    List<object[]> retry;
                    do
                    {
                        retry = db.Fetch("SELECT path FROM input WHERE done=0 AND ready=0 AND path>? ORDER BY path LIMIT 128", cursor);
                        foreach (var item in retry)
                        {
                            cursor = (string)item[0];
                            inspect(cursor, scanned);
                        }
                    }
                    while (retry.Count == 128 && (finishing || !stop.IsCancellationRequested));
                    double now = timer.Elapsed.TotalSeconds, cutoff = finalPass ? double.MaxValue : now - settle, blocked = double.MaxValue, seen = double.MaxValue;
                    if (!finalPass && (!idle.HasValue || now < activity + idle.Value))
                    {
                        var fence = db.Fetch("SELECT min(mid),min(CASE WHEN mid IS NULL THEN first END) FROM input WHERE done=0 AND (ready=0 OR changed>?) AND first>?", cutoff, now - grace)[0];
                        if (fence[0] != null)
                            blocked = (double)fence[0];
                        if (fence[1] != null)
                            seen = (double)fence[1];
                    }

                    foreach (var item in db.Fetch("SELECT path,error FROM input WHERE done=0 AND ready=0 AND notified=0 AND first<=? LIMIT 128", now - grace))
                    {
                        log("等待 " + Path.GetFileName((string)item[0]) + "：" + item[1]);
                        db.Run("UPDATE input SET notified=1 WHERE path=?", item[0]);
                    }

                    bool emitted = false, barrier = false;
                    long total = progress != null && replay ? (long)db.Fetch("SELECT count(*) FROM input WHERE ready=1")[0][0] : 0;
                    long waiting = 0, incomplete = 0;
                    long oldest = Stopwatch.GetTimestamp();
                    if (progress != null) {
                        var snapshot = db.Fetch("SELECT count(*),min(readable) FROM input WHERE done=0 AND ready=1")[0];
                        waiting=(long)snapshot[0];
                        if (snapshot[1]!=null) oldest=(long)snapshot[1];
                        incomplete=(long)db.Fetch("SELECT count(*) FROM input WHERE done=0 AND ready=0")[0][0];
                        progress.Intake(waiting,incomplete,(Stopwatch.GetTimestamp()-oldest)/(double)Stopwatch.Frequency);
                    }
                    long nextAgeSample=0;
                    Action updateIntake=delegate {
                        if (progress==null) return;
                        long tickNow=Stopwatch.GetTimestamp();
                        if (waiting>0 && tickNow>=nextAgeSample) {
                            var stamp=db.Fetch("SELECT min(readable) FROM input WHERE done=0 AND ready=1")[0][0];
                            if (stamp!=null) oldest=(long)stamp;
                            nextAgeSample=tickNow+Stopwatch.Frequency/5;
                        }
                        progress.Intake(waiting,incomplete,(tickNow-oldest)/(double)Stopwatch.Frequency);
                    };
                    while (!barrier && (finishing || !stop.IsCancellationRequested))
                    {
                        var batch = db.Fetch("SELECT path,mid,size,stamp,first,readable FROM input WHERE ready=1 AND done=0 AND changed<=? AND mid<=? ORDER BY mid,path LIMIT 128", cutoff, blocked);
                        if (batch.Count == 0)
                            break;
                        foreach (var v in batch)
                        {
                            if (stop.IsCancellationRequested && !finishing)
                                break;
                            if ((double)v[4] >= seen)
                            {
                                barrier = true;
                                break;
                            }

                            name = (string)v[0];
                            double mid = (double)v[1];
                            if (mid <= last)
                                log("跳过 " + Path.GetFileName(name) + (mid == last ? "：重复曝光中点" : "：晚到曝光"));
                            else
                            {
                                FieldImage f = null;
                                try
                                {
                                    var fi = new FileInfo(name);
                                    if (fi.Length != (long)v[2] || fi.LastWriteTimeUtc.Ticks != (long)v[3])
                                        throw new IOException("文件仍在变化");
                                    f = FieldImage.Read(name, false, pixels);
                                    fi.Refresh();
                                    if (f.Midpoint != mid || fi.Length != (long)v[2] || fi.LastWriteTimeUtc.Ticks != (long)v[3])
                                        throw new IOException("读取期间文件发生变化");
                                }
                                catch (Exception ex)
                                {
                                    if (!FileError(ex))
                                        throw;
                                    db.Run("UPDATE input SET ready=0,readable=NULL,error=? WHERE path=?", ex.Message, name);
                                    waiting--; incomplete++;
                                    updateIntake();
                                    if (!finalPass && now - (double)v[4] < grace)
                                    {
                                        barrier = true;
                                        break;
                                    }

                                    continue;
                                }

                                pixels = previousPixels;
                                previousPixels = f.Pixels;
                                if (progress != null) progress.Stage("正在处理曝光", handled, total);
                                var row=new Exposure(name,f) { ReadableTicks=(long)v[5] };
                                accept(row,f);
#if ARRIVAL_BENCHMARK
                                ArrivalBenchmark.Measured(mid);
#endif
                                received = true;
                                last = mid;
                                emitted = true;
                                activity = timer.Elapsed.TotalSeconds;
                            }

                            db.Run("UPDATE input SET done=1 WHERE path=?", name);
                            handled++;
                            waiting--;
                            updateIntake();
                            if (progress != null) progress.Stage("正在处理曝光", handled, total);
                        }
                    }

                    if (progress != null && !emitted) {
                        progress.Stage("等待下一张完整曝光", handled);
                        if (!received) {
                            var invalid = db.Fetch("SELECT error FROM input WHERE done=0 AND ready=0 LIMIT 1");
                            progress.Explain(invalid.Count == 0 ? "数据量不足，尚未读到完整曝光。" : "尚无可用曝光：" + invalid[0][0]);
                        }
                    }
                    if (finalPass || (!stop.IsCancellationRequested && !emitted && idle.HasValue && timer.Elapsed.TotalSeconds >= activity + idle.Value))
                    {
                        string after = "";
                        List<object[]> remaining;
                        do
                        {
                            remaining = db.Fetch("SELECT path,error FROM input WHERE done=0 AND path>? ORDER BY path LIMIT 128", after);
                            foreach (var item in remaining)
                            {
                                after = (string)item[0];
                                log("跳过 " + after + "：" + item[1]);
                            }
                        }
                        while (remaining.Count == 128);
                        if (progress!=null) progress.EndIntake();
                        return;
                    }

                    if (review!=null) review(pixels, !emitted && waiting==0);
                    if (!emitted)
                        tick();
                    stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(idle.HasValue ? Math.Max(.005, Math.Min(poll, activity + idle.Value - timer.Elapsed.TotalSeconds)) : poll));
                }
            }
        }

        static bool FileError(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is FormatException || e is OverflowException;
        }
    }
}
