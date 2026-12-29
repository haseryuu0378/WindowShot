using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class TestCard : Form
{
    protected override bool ShowWithoutActivation => Text.EndsWith(" B");

    static TestCard Make(Color color,string title)
    {
        return new TestCard {
            ClientSize = new Size(480,270), Location = new Point(60,70),
            StartPosition = FormStartPosition.Manual, FormBorderStyle=FormBorderStyle.None,
            ShowInTaskbar=title.EndsWith(" A"), Text=title, BackColor=color
        };
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    [STAThread]
    static int Main(string[] args)
    {
        string dir=Path.Combine(Path.GetTempPath(),"WindowShot 画像テスト "+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        int status=1;
        using var target=Make(Color.FromArgb(18,160,141),"WindowShot 試験ウィンドウ A");
        using var cover=Make(Color.FromArgb(234,42,95),"WindowShot 試験ウィンドウ B");
        var marker=new Panel { Location=new Point(30,30), Size=new Size(120,80),BackColor=Color.FromArgb(250,181,24) };
        target.Controls.Add(marker);
        int pid=Process.GetCurrentProcess().Id;
        async Task<int> Capture(string flags)
        {
            var info = new ProcessStartInfo(args[0], "--pid "+pid+" --out \""+dir+"\" "+flags)
                { UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true, StandardErrorEncoding=System.Text.Encoding.UTF8 };
            using var process=Process.Start(info);
            if(!await Task.Run(()=>process.WaitForExit(18000))) throw new Exception("Capture timeout");
            if(process.ExitCode!=0) Console.WriteLine(process.StandardError.ReadToEnd());
            return process.ExitCode;
        }
        target.Shown+=async (_,e)=>
        {
            try
            {
                cover.Show(target);
                cover.Location=target.Location;
                await Task.Delay(600);
                Check(cover.Visible && cover.Bounds==target.Bounds,"test cards overlap");
                Check(await Capture("--title 試験ウィンドウ")!=0 && Directory.GetFiles(dir).Length==0,"reject ambiguous target");
                Check(await Capture("--title nonexistent")!=0 && Directory.GetFiles(dir).Length==0,"reject absent target");
                Check(await Capture("--title \"試験ウィンドウ A\" --count 2 --interval-ms 450 --name 重なり確認")==0,"capture by title with Japanese names");
                Check(await Capture("--hwnd 0x"+target.Handle.ToInt64().ToString("X")+" --delay-ms 100")==0,"capture by handle");
                var files=Directory.GetFiles(dir,"*.png");
                Check(files.Length==3,"one single and two timed PNGs");
                foreach(string file in files)
                {
                    using var image=new Bitmap(file);
                    Color c=image.GetPixel(image.Width/2,image.Height/2), mark=image.GetPixel(image.Width/6,image.Height/4);
                    Console.WriteLine($"{image.Width}x{image.Height}  center={c}  marker={mark}");
                    Check(c.G>c.R+45 && c.A>230 && mark.R>mark.B+80 && mark.G>mark.B+50,"target pixels, no foreground card");
                }
                cover.Hide();
                target.Activate();
                target.BringToFront();
                await Task.Delay(450);
                if (Form.ActiveForm!=target) { Console.WriteLine("Activate test card A"); for(int attempt=0;attempt<150 && Form.ActiveForm!=target;attempt++) await Task.Delay(200); }
                await Task.Delay(1700);
                int clicks=0;
                marker.Click+=(s,a)=>clicks++;
                string flags="--hwnd 0x"+target.Handle.ToInt64().ToString("X")+" --delay-ms 200 ";
                string routePath=Path.Combine(dir,"操作ログ.txt");
                string route="\""+routePath+"\"";
                string steps="\"check;move 77 65;wait 80;click;wait 80;check\"";
                Check(await Capture(flags+"--learn "+route+" --steps "+steps)==0 && clicks==1,"learn route and click only target: "+clicks);
                File.AppendAllText(routePath,"  # 無効な手順;click\r\n",new System.Text.UTF8Encoding(false));
                Check(await Capture(flags+"--replay "+route)==0 && clicks==2,"replay both checkpoints and skip commented steps");
                marker.Left+=160;
                await Task.Delay(200);
                Check(await Capture(flags+"--replay "+route)!=0 && clicks==2,"stop on changed image");
                marker.Left-=160;
                Check(await Capture(flags+"--replay "+route+" --relative")!=0 && clicks==2,"stop on wrong input mode");
                Check(await Capture(flags+"--learn "+route+" --steps "+steps)!=0 && clicks==2,"never overwrite a route");
                Check(await Capture(flags+"--learn \""+dir+"\" --steps \"move 77 65;click\"")!=0 && clicks==2,"reject directory as log before input");
                Check(await Capture(flags+"--learn \""+Path.Combine(dir,"invalid.txt")+"\" --steps \"move 80 65;click;move -1 600\"")!=0 && clicks==2,"validate whole route before input");
                Check(await Capture(flags+"--learn \""+Path.Combine(dir,"no-start.txt")+"\" --steps \"click\"")!=0 && clicks==2,"reject pointer click with no position");
                string live="\""+Path.Combine(dir,"実操作.txt")+"\"";
                var recording=Capture(flags+"--record "+live+" --duration-ms 3300");
                await Task.Delay(850);
                Check(await Capture(flags+"--replay "+route)==0 && clicks==3,"input during mouse recording");
                Check(await recording==0,"record mouse input on test card");
                Check(await Capture(flags+"--replay "+live)==0 && clicks==4,"click from live recording");
                Console.WriteLine(dir);
                status=0;
            }
            catch(Exception error) {Console.Error.WriteLine(error);Console.Error.WriteLine(dir);}
            finally {cover.Close();target.Close();}
        };
        Application.Run(target);
        return status;
    }
}
