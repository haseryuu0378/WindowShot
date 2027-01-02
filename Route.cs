using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Graphics.DirectX.Direct3D11;

internal static partial class WindowShot
{
    // Temporary mouse-only raw input registration. No keyboard or text is recorded.
    sealed class Route
    {
        [StructLayout(LayoutKind.Sequential)] struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
        [StructLayout(LayoutKind.Sequential)] struct Input
        {
            public uint Type, Padding; // x64 INPUT union starts at offset 8.
            public int X, Y, Data;
            public uint Flags, Time;
            public IntPtr Extra;
        }
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rectangle rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
        [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Device[] list, uint count, int size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint command, IntPtr data, ref uint size, uint header);

        readonly Target target;
        readonly IDirect3DDevice device;
        readonly string folder, path;
        readonly bool relative, scoped;
        readonly Size size;
        readonly Point origin;
        readonly string header;
        readonly List<string> lines = new List<string>();
        readonly Stopwatch elapsed = new Stopwatch();
        readonly string run = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        volatile bool cancel;
        int sequence, held;
        long last;

        static bool Down(int key) => GetAsyncKeyState(key) < 0;
        Point Origin()
        {
            var p = Point.Empty;
            if (!ClientToScreen(target.Handle, ref p)) throw new InvalidOperationException("座標の取得に失敗しました。");
            return p;
        }
        Size ClientSize()
        {
            if (!GetClientRect(target.Handle, out Rectangle r) || r.Width <= 0 || r.Height <= 0)
                throw new InvalidOperationException("対象のサイズを取得できません。");
            return r.Size;
        }
        public Route(Target target, IDirect3DDevice device, string folder, string path, bool relative, bool scoped)
        {
            SetProcessDPIAware();
            this.scoped=scoped;
            this.target=target; this.device=device; this.folder=folder;
            this.path=Path.GetFullPath(path); this.relative=relative;
            target.Check();
            size=ClientSize(); origin=Origin();
            using var process = Process.GetProcessById(target.Pid);
            header = $"WindowShot/1\t{(relative ? "relative" : "pointer")}\t{size.Width}\t{size.Height}\t{process.MainModule.FileName}";
        }

        // Offline validation uses the same command parser, without a target or an input device.
        Route(Profile profile, string file)
        {
            path=file;
            scoped=true;
            relative=profile.Relative;
            var raw=File.ReadAllLines(file,new UTF8Encoding(false,true));
            var fields=raw.Length==0 ? Array.Empty<string>() : raw[0].Split('\t');
            if (fields.Length!=5 || fields[0]!="WindowShot/1" || fields[1]!=(relative ? "relative" : "pointer") ||
                !Profile.IsExecutablePath(fields[4]) ||
                (profile.Executable!=null && !string.Equals(fields[4],profile.Executable,StringComparison.OrdinalIgnoreCase)) ||
                (profile.ProcessName!=null && !string.Equals(Path.GetFileNameWithoutExtension(fields[4]),profile.ProcessName,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("プロファイルと操作ログの実行ファイルまたは操作モードが一致しません。");
            size=new Size(Number(fields[2],1,int.MaxValue),Number(fields[3],1,int.MaxValue));
            if (fields[2]!=size.Width.ToString() || fields[3]!=size.Height.ToString())
                throw new InvalidDataException("操作ログの表示領域のサイズが不正です。");
            lines.AddRange(Split(string.Join("\n",raw.Skip(1))));
        }

        public static void Validate(Profile profile, string file)
        {
            var route=new Route(profile,file);
            route.Prepare(false,true);
            Console.WriteLine("検証OK " + file);
        }

        void Guard()
        {
            if (cancel || Down(27)) throw new OperationCanceledException("操作を中止しました。");
            target.Check();
            if (GetForegroundWindow()!=target.Handle || ClientSize()!=size || Origin()!=origin)
                throw new InvalidOperationException("対象が最前面でないか、位置またはサイズが変わりました。");
        }
        Point Pointer()
        {
            Guard();
            if (!GetCursorPos(out Point p) || GetAncestor(WindowFromPoint(p),2)!=target.Handle)
                throw new InvalidOperationException("ポインターが対象の外にあります。");
            p.Offset(-origin.X,-origin.Y);
            if (!new Rectangle(Point.Empty,size).Contains(p)) throw new InvalidOperationException("操作範囲外です。");
            return p;
        }
        void Wait(int ms)
        {
            long end=elapsed.ElapsedMilliseconds+ms;
            do
            {
                Guard();
                long remaining=end-elapsed.ElapsedMilliseconds;
                if(remaining<=0) break;
                Thread.Sleep((int)Math.Min(5,remaining));
            } while(true);
        }
        static void Send(int flags, int x=0, int y=0, int data=0)
        {
            var input=new Input { Flags=(uint)flags, X=x, Y=y, Data=data };
            if (SendInput(1,new[]{input},Marshal.SizeOf<Input>())!=1) throw new InvalidOperationException("マウス入力に失敗しました。");
        }
        void Release()
        {
            if (held==0) return;
            Send(held==1 ? 4 : 16);
            held=0;
        }

        string Reference(int n)
        {
            string file=path+"."+n.ToString("000")+".png";
            if (scoped) Profile.CheckLink(file);
            return file;
        }
        static bool PathExists(string file) => File.Exists(file) || Directory.Exists(file);
        static void Save(Bitmap bitmap,string file)
        {
            using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            bitmap.Save(output,ImageFormat.Png);
            Console.WriteLine(file);
        }
        // Compare high-contrast UI edges. Ignore small changes in particles and clock digits.
        static bool Similar(Bitmap a,Bitmap b,Rectangle area)
        {
            if (a.Size!=b.Size || !new Rectangle(Point.Empty,a.Size).Contains(area)) return false;
            int edges=0,changes=0;
            int L(Bitmap image,int x,int y)
            {
                Color c=image.GetPixel(x,y);
                return (c.R+2*c.G+c.B)/4;
            }
            for(int y=area.Top+2;y<area.Bottom-2;y+=3)
            for(int x=area.Left+2;x<area.Right-2;x+=3)
            {
                int l=L(a,x,y), r=L(b,x,y);
                int ax=l-L(a,x-2,y), ay=l-L(a,x,y-2);
                int bx=r-L(b,x-2,y), by=r-L(b,x,y-2);
                if (Math.Abs(ax)<36 && Math.Abs(ay)<36 && Math.Abs(bx)<36 && Math.Abs(by)<36) continue;
                edges++;
                if (Math.Abs(ax-bx)>28 || Math.Abs(ay-by)>28 || Math.Abs(l-r)>45) changes++;
            }
            return edges>=16 && changes*100<=edges*22;
        }
        void Shot(bool learn,bool check, int[] v)
        {
            Guard();
            using var image=Capture(target,device);
            Guard();
            var area=v.Length==0 ? new Rectangle(Point.Empty,image.Size) : new Rectangle(v[0],v[1],v[2],v[3]);
            if (check && learn)
            {
                if (!Similar(image,image,area)) throw new InvalidOperationException("照合範囲に目印が不足しています。");
                Save(image,Reference(++sequence));
                return;
            }
            Directory.CreateDirectory(folder);
            Save(image,Path.Combine(folder,$"route_{run}_{++sequence:000}.png"));
            if (!check) return;
            using var expected=new Bitmap(Reference(sequence));
            if(!Similar(expected,image,area)) throw new InvalidOperationException($"確認地点 {sequence} の画面が違うため停止しました。");
            Console.WriteLine("一致 "+sequence);
        }

        static IEnumerable<string> Split(string steps)
        {
            foreach (string line in steps.Split('\n'))
            {
                if (line.TrimStart().StartsWith("#")) continue;
                foreach (string part in line.Split(';'))
                {
                    string command=part.Trim();
                    if (command.Length!=0 && !command.StartsWith("#")) yield return command;
                }
            }
        }
        Action Prepare(bool learn, bool verifyImages=false)
        {
            int button=0, checkpoints=0;
            bool positioned=relative;
            long deadline=0;
            var commands=new List<Action>();
            foreach(string line in lines)
            {
                var words=line.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
                var v=words.Skip(1).Select(int.Parse).ToArray();
                int n=v.Length;
                string op=words[0];
                switch(op)
                {
                    case "wait" when n==1 && v[0]>=0 && v[0]<=300000:
                        commands.Add(()=>{
                            deadline+=v[0];
                            long left=deadline-elapsed.ElapsedMilliseconds;
                            if(left>0) Wait((int)left);
                        }); break;
                    case "look" when relative && n==2 && v.All(x=>x>=-4096 && x<=4096):
                        commands.Add(()=>{Pointer(); Send(1,v[0],v[1]);}); break;
                    case "move" when !relative && n==2 && new Rectangle(Point.Empty,size).Contains(v[0],v[1]):
                        positioned=true;
                        commands.Add(()=>{
                            Guard();
                            var p=new Point(origin.X+v[0],origin.Y+v[1]);
                            if (GetAncestor(WindowFromPoint(p),2)!=target.Handle || !SetCursorPos(p.X,p.Y) || Pointer()!=new Point(v[0],v[1]))
                                throw new InvalidOperationException("移動先が対象外です。");
                        }); break;
                    case "down" when positioned && n==1 && button==0 && (v[0]==1 || v[0]==2):
                        button=v[0];
                        commands.Add(()=>{Pointer(); Send(v[0]==1?2:8); held=v[0];}); break;
                    case "up" when n==1 && button!=0 && button==v[0]:
                        button=0; commands.Add(()=>{Pointer(); Release();}); break;
                    case "click" when positioned && n==0 && button==0:
                        commands.Add(()=>{Pointer(); Send(2); held=1; Wait(65); Release(); deadline=elapsed.ElapsedMilliseconds;}); break;
                    case "wheel" when positioned && n==1 && v[0]>=-1200 && v[0]<=1200:
                        commands.Add(()=>{Pointer(); Send(0x800,0,0,v[0]);}); break;
                    case "check" when button==0 && (n==0 || (n==4 && v.All(x=>x>=0 && x<=32768) && v[2]>4 && v[3]>4)):
                        string file=Reference(++checkpoints);
                        if (learn ? PathExists(file) : !File.Exists(file)) throw new IOException("照合画像を確認してください "+file);
                        if (verifyImages)
                        {
                            using var image=new Bitmap(file);
                            if (image.RawFormat.Guid!=ImageFormat.Png.Guid ||
                                (n==4 && !new Rectangle(Point.Empty,image.Size).Contains(new Rectangle(v[0],v[1],v[2],v[3]))))
                                throw new InvalidDataException("照合画像または照合範囲が不正です。 " + file);
                        }
                        commands.Add(()=>{Shot(learn,true,v); deadline=elapsed.ElapsedMilliseconds;}); break;
                    default: throw new ArgumentException("不正な操作 "+line);
                }
            }
            if (button!=0 || commands.Count==0 || commands.Count>100000) throw new ArgumentException("手順が空か未完了、または長すぎます。");
            return () =>
            {
                deadline=elapsed.ElapsedMilliseconds;
                foreach(var command in commands) {Guard();command();}
            };
        }
        void Log(string op)
        {
            long now=elapsed.ElapsedMilliseconds;
            if (now>last) lines.Add("wait "+(now-last));
            lines.Add(op);
            last=now;
        }

        sealed class MouseWindow : System.Windows.Forms.NativeWindow, IDisposable
        {
            readonly Route route;
            readonly IntPtr buffer=Marshal.AllocHGlobal(64);
            public Exception Error;
            public MouseWindow(Route owner)
            {
                route=owner;
                CreateHandle(new System.Windows.Forms.CreateParams { Parent=new IntPtr(-3) });
                var d=new Device { Page=1, Usage=2, Flags=0x100, Window=Handle };
                if(!RegisterRawInputDevices(new[]{d},1,Marshal.SizeOf<Device>())) throw new InvalidOperationException("マウスの登録に失敗しました。");
            }
            protected override void WndProc(ref System.Windows.Forms.Message m)
            {
                if (m.Msg==0xff && Error==null)
                {
                    try
                    {
                        route.Guard();
                        uint count=64;
                        // RAWINPUTHEADER on x64 is 24 bytes, followed by RAWMOUSE.
                        if(GetRawInputData(m.LParam,0x10000003,buffer,ref count,24)!=48 || Marshal.ReadInt32(buffer)!=0)
                            throw new InvalidOperationException("マウスデータを読み取れません。");
                        route.Mouse(Marshal.ReadInt16(buffer,28),Marshal.ReadInt16(buffer,30),
                            Marshal.ReadInt32(buffer,36),Marshal.ReadInt32(buffer,40), (Marshal.ReadInt16(buffer,24)&1)!=0);
                    }
                    catch(Exception ex){Error=ex;}
                }
                base.WndProc(ref m);
            }
            public void Dispose()
            {
                var d=new Device { Page=1, Usage=2, Flags=1 };
                RegisterRawInputDevices(new[]{d},1,Marshal.SizeOf<Device>());
                DestroyHandle();
                Marshal.FreeHGlobal(buffer);
            }
        }
        int recordingButton;
        Point previous=new Point(-1,-1);
        void Mouse(int flags,int wheel,int dx,int dy,bool absolute)
        {
            var p=Pointer();
            if(relative)
            {
                if(absolute) throw new InvalidOperationException("相対入力に対応したマウスを使用してください。");
                if(dx!=0 || dy!=0) Log($"look {dx} {dy}");
            }
            else if(p!=previous)
            {
                Log($"move {p.X} {p.Y}");
                previous=p;
            }
            if((flags&0x400)!=0) Log("wheel "+wheel);
            for(int i=0;i<4;i++)
            {
                if ((flags&(1<<i))==0) continue;
                int button=i/2+1;
                bool down=(i%2)==0;
                if (recordingButton!=(down?0:button)) throw new InvalidOperationException("左右ボタンの同時押しには対応していません。");
                Log((down?"down ":"up ")+button);
                recordingButton=down?button:0;
            }
        }

        void Record(int duration)
        {
            Console.WriteLine("記録中  F8 画面照合地点を追加 / F9 保存 / Esc 中止");
            using var window=new MouseWindow(this);
            bool f8=false;
            while(true)
            {
                Guard();
                System.Windows.Forms.Application.DoEvents();
                if(window.Error!=null) throw window.Error;
                if(lines.Count>99000 || elapsed.ElapsedMilliseconds>300000) throw new InvalidOperationException("記録の上限です。");
                if (recordingButton==0 && (Down(120) || (duration>0 && elapsed.ElapsedMilliseconds>=duration))) break;
                bool mark=Down(119);
                if(mark && !f8 && recordingButton==0)
                {
                    Log("check");
                    Shot(true,true,Array.Empty<int>());
                    last=elapsed.ElapsedMilliseconds;
                }
                f8=mark;
                Thread.Sleep(2);
            }
            if (lines.Count==0) throw new InvalidOperationException("記録する操作がありません。");
            if(elapsed.ElapsedMilliseconds>last) lines.Add("wait "+(elapsed.ElapsedMilliseconds-last));
        }

        public void Run(string mode, string steps, int delay, int duration)
        {
            bool learn=mode!="--replay";
            if (learn && (PathExists(path) || PathExists(Reference(1))))
                throw new IOException("新しいログ名を指定してください。");
            if (!learn)
            {
                var raw=File.ReadAllLines(path,new UTF8Encoding(false,true));
                if (raw.Length==0 || !string.Equals(raw[0],header,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("実行ファイル、記録モード、またはサイズが一致しません。");
                lines.AddRange(Split(string.Join("\n",raw.Skip(1))));
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if(mode=="--learn") lines.AddRange(Split(steps));
            }
            Action execute=mode=="--record" ? null : Prepare(learn);
            if (scoped) Directory.CreateDirectory(folder);
            Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;cancel=true;};
            Console.WriteLine(header);
            Console.WriteLine("対象を最前面にしてください。Esc で中止します。");
            var start=Stopwatch.StartNew();
            while(start.ElapsedMilliseconds<delay)
            {
                if(cancel||Down(27)) throw new OperationCanceledException();
                Thread.Sleep(10);
            }
            Guard();
            if(Down(1)||Down(2)||Down(119)||Down(120)) throw new InvalidOperationException("ボタンを離してから開始してください。");
            elapsed.Start();
            try
            {
                if(mode=="--record") Record(duration); else execute();
                if(learn)
                {
                    Guard();
                    using var writer=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false));
                    writer.WriteLine(header);
                    foreach(var line in lines) writer.WriteLine(line);
                    Console.WriteLine(path);
                }
                Wait(250); Shot(false,false,Array.Empty<int>());
            }
            finally { Release(); }
        }
    }
}
