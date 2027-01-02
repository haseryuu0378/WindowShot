using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

[assembly: System.Reflection.AssemblyTitle("WindowShot")]
[assembly: System.Reflection.AssemblyProduct("WindowShot")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.1.0")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 haseryuu0378")]

internal static partial class WindowShot
{
    [ComImport, Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICaptureInterop
    {
        [PreserveSig] int CreateForWindow(IntPtr hwnd, ref Guid iid, out IntPtr item);
    }

    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software,
        uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    delegate bool WindowCallback(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    static GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        var interop = (ICaptureInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
        var iid = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        Marshal.ThrowExceptionForHR(interop.CreateForWindow(hwnd, ref iid, out IntPtr p));
        try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(p); }
        finally { Marshal.Release(p); }
    }

    static IDirect3DDevice CreateDevice()
    {
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, dxgi = IntPtr.Zero, wrapper = IntPtr.Zero;
        try
        {
            // D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_SDK_VERSION
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 32, IntPtr.Zero, 0, 7,
                out device, out _, out context));
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out wrapper));
            return (IDirect3DDevice)Marshal.GetObjectForIUnknown(wrapper);
        }
        finally
        {
            foreach (var p in new[]{wrapper, dxgi, context, device}) if (p != IntPtr.Zero) Marshal.Release(p);
        }
    }

    sealed class Target
    {
        public IntPtr Handle;
        public int Pid;
        public string Name, Title;
        public override string ToString() => $"0x{Handle.ToInt64():X}\t{Pid}\t{Name}\t{Title}";
        public void Check()
        {
            if (GetWindowThreadProcessId(Handle, out int pid) == 0 || pid != Pid || !IsWindowVisible(Handle))
                throw new InvalidOperationException("対象が閉じたか非表示になりました。");
            if (IsIconic(Handle)) throw new InvalidOperationException("最小化を解除してから撮影してください。");
        }
    }

    static List<Target> Find(string process, string title, long handle, int processId, string executable)
    {
        var matches = new List<Target>();
        EnumWindows((h, data) =>
        {
            if ((handle != 0 && h.ToInt64() != handle) || !IsWindowVisible(h)) return true;
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(h, out int pid);
            if (processId != 0 && pid != processId) return true;
            var buffer = new StringBuilder(2048);
            if (GetWindowText(h, buffer, buffer.Capacity) == 0 && handle == 0) return true;
            string caption = buffer.ToString();
            if (title != null && caption.IndexOf(title, StringComparison.OrdinalIgnoreCase) < 0) return true;
            try
            {
                using var app = Process.GetProcessById(pid);
                string name = app.ProcessName;
                if ((process == null || string.Equals(name, process, StringComparison.OrdinalIgnoreCase)) &&
                    (executable == null || string.Equals(app.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase)))
                    matches.Add(new Target { Handle=h, Pid=pid, Title=caption, Name=name });
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
            return true;
        }, IntPtr.Zero);
        return matches;
    }

    static Bitmap Capture(Target target, IDirect3DDevice device)
    {
        target.Check();
        var item = CreateItem(target.Handle);
        target.Check();
        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0) throw new InvalidOperationException("対象サイズが不正です。");
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        using var session = pool.CreateCaptureSession(item);
        if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession","IsCursorCaptureEnabled"))
            session.IsCursorCaptureEnabled = false;
        session.StartCapture();
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 5000)
        {
            target.Check();
            using var frame = pool.TryGetNextFrame();
            if (frame == null) { Thread.Sleep(15); continue; }
            if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                throw new InvalidOperationException("撮影中にウィンドウの大きさが変わりました。もう一度実行してください。");
            var op = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
            while (op.Status == Windows.Foundation.AsyncStatus.Started)
            {
                if (timer.ElapsedMilliseconds > 8000) { op.Cancel(); throw new TimeoutException("フレームの転送がタイムアウトしました。"); }
                Thread.Sleep(2);
            }
            using var bitmap = op.GetResults();
            int w = size.Width, h = size.Height;
            var pixels = new byte[checked(w*h*4)];
            var buffer = new Windows.Storage.Streams.Buffer((uint)pixels.Length);
            bitmap.CopyToBuffer(buffer);
            using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
                reader.ReadBytes(pixels);
            var result = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            var locked = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, result.PixelFormat);
            try { Marshal.Copy(pixels, 0, locked.Scan0, pixels.Length); }
            finally { result.UnlockBits(locked); }
            return result;
        }
        throw new TimeoutException("ウィンドウから映像を取得できません。デスクトップ全体への切り替えは行いません。");
    }

    static int Number(string text, int min, int max)
    {
        if (!int.TryParse(text, out int value) || value < min || value > max)
            throw new ArgumentException($"数値は {min} ～ {max} で指定してください。");
        return value;
    }

    [MTAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if (args.Length == 0 || args.Contains("--help"))
            {
                Console.WriteLine("WindowShot 1.1.0  |  MIT License");
                Console.WriteLine("WindowShot --create-profile 案件名 [--process アプリ名] [--exe フルパス] [--title タイトル] [--relative] [--delay-ms 3000]");
                Console.WriteLine("WindowShot --list-profiles");
                Console.WriteLine("WindowShot --profile 案件名 [--list | --validate ログ | 撮影・操作オプション]");
                Console.WriteLine("  プロファイル使用時のログは Routes 内、--out は Captures 内の相対パスです。");
                Console.WriteLine("WindowShot --process アプリ名 | --title タイトルの一部 | --pid PID | --hwnd 0x番号");
                Console.WriteLine("  [--list] [--out 保存フォルダ] [--name ファイル名の先頭] [--delay-ms 0] [--count 1] [--interval-ms 2000]");
                Console.WriteLine("  [--record ログ | --learn ログ --steps 手順 | --replay ログ] [--relative] [--delay-ms 3000] [--duration-ms 記録時間]");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--list-profiles")
            {
                Profile.ListProfiles();
                return 0;
            }
            string profileName=null, create=null, executable=null;
            string mode=null, route=null, steps=null;
            bool relative=false;
            int duration=0;
            string process = null, title = null, prefix = null;
            string folder = null;
            bool list = false;
            int count = 1, delay = 0, interval = 2000, pid = 0;
            long hwnd = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string key = args[i];
                if (key == "--relative") { relative=true; continue; }
                if (key == "--list") { list = true; continue; }
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--"))
                    throw new ArgumentException("値が必要です " + key);
                var arg = args[i];
                switch (key)
                {
                    case "--profile": case "--create-profile":
                        if (profileName != null || create != null) throw new ArgumentException("案件は1つだけ指定してください。");
                        if (key == "--profile") profileName=arg; else create=arg;
                        break;
                    case "--exe": executable=arg; break;
                    case "--process": process = arg.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? arg.Substring(0,arg.Length-4) : arg; break;
                    case "--record": case "--learn": case "--replay": case "--validate":
                        if(mode!=null) throw new ArgumentException("操作モードは1つだけ指定してください。");
                        mode=key; route=arg; break;
                    case "--duration-ms": duration=Number(arg,100,299000); break;
                    case "--steps": steps=arg; break;
                    case "--title": title = arg; break;
                    case "--pid": pid = Number(arg,1,int.MaxValue); break;
                    case "--hwnd":
                        hwnd = arg.StartsWith("0x",StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(arg,16) : long.Parse(arg,CultureInfo.InvariantCulture);
                        if (hwnd <= 0) throw new ArgumentException("無効なウィンドウ番号です。");
                        break;
                    case "--out": folder = arg; break;
                    case "--name": prefix = arg; break;
                    case "--count": count = Number(arg,1,100); break;
                    case "--interval-ms": interval = Number(arg,250,60000); break;
                    case "--delay-ms": delay = Number(arg,0,120000); break;
                    default: throw new ArgumentException("不明なオプション " + key);
                }
            }
            bool hasDelay = args.Contains("--delay-ms");
            bool hasSeries = args.Contains("--count") || args.Contains("--interval-ms");
            if (create != null)
            {
                if (mode != null || list || pid != 0 || hwnd != 0 || steps != null || duration != 0 ||
                    prefix != null || folder != null || hasSeries)
                    throw new ArgumentException("作成時は対象、操作モード、操作開始の待ち時間のみ指定できます。");
                Profile.Create(create, process, title, executable, relative, hasDelay ? delay : 3000);
                return 0;
            }
            if (executable != null) throw new ArgumentException("--exe は --create-profile で使用してください。");
            if ((duration!=0 && mode!="--record") || (mode=="--learn")!=(steps!=null) || (mode==null && relative) ||
                (mode!=null && (list || count!=1 || prefix!=null || interval!=2000)))
                throw new ArgumentException("操作モードとオプションの組み合わせを確認してください。");
            int routeDelay = hasDelay ? delay : 3000;
            if (profileName != null)
            {
                if (process != null || title != null || relative)
                    throw new ArgumentException("案件の対象と操作モードは profile.ini で設定します。追加の絞り込みには --pid または --hwnd を使ってください。");
                var profile = Profile.Load(profileName);
                process = profile.ProcessName;
                title = profile.Title;
                executable = profile.Executable;
                relative = profile.Relative;
                if (!hasDelay) routeDelay = profile.Delay;
                if (route != null) route = profile.RoutePath(route);
                if (mode == "--validate")
                {
                    if (pid != 0 || hwnd != 0 || folder != null || hasDelay || hasSeries)
                        throw new ArgumentException("--validate には案件名とログのみ指定してください。");
                    Route.Validate(profile, route);
                    return 0;
                }
                folder = profile.CapturePath(folder);
            }
            else
            {
                if (mode == "--validate") throw new ArgumentException("--validate には --profile が必要です。");
                folder = folder == null ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Captures") : Path.GetFullPath(folder);
            }
            if (!list && process == null && title == null && pid == 0 && hwnd == 0)
                throw new ArgumentException("対象を指定してください。");
            var matches = Find(process, title, hwnd, pid, executable);
            if (list || matches.Count != 1)
            {
                foreach (var m in matches) Console.WriteLine(m);
                if (list) return 0;
                if (matches.Count == 0) throw new InvalidOperationException("対象のウィンドウが見つかりません。");
                throw new InvalidOperationException("候補が複数あります。--hwnd などで絞り込んでください。");
            }
            var target = matches.Single();
            prefix = prefix ?? target.Name;
            if (prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException("ファイル名に使えない文字があります。");
            if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Windows のウィンドウキャプチャを使用できません。");
            if (mode!=null)
            {
                using var mouse = profileName == null ? null : Profile.ReserveMouse();
                using var routeDevice=CreateDevice();
                new Route(target,routeDevice,folder,route,relative,profileName != null).Run(mode,steps,routeDelay,duration);
                return 0;
            }
            Thread.Sleep(delay);
            using var device = CreateDevice();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                int wait = (int)(i * interval - clock.ElapsedMilliseconds);
                if (wait > 0) Thread.Sleep(wait);
                using var bitmap = Capture(target, device);
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{i+1:000}.png");
                using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    bitmap.Save(output, ImageFormat.Png);
                Console.WriteLine(file);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WindowShot: {ex.Message} (0x{ex.HResult:X8})");
            return 1;
        }
    }
}
