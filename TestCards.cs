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
        Task<int> Capture(string flags) => Run(args[0],"--pid "+pid+" --out \""+dir+"\" "+flags);
        async Task<int> Run(string exe,string options)
        {
            var info = new ProcessStartInfo(exe,options)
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

                // Use a private EXE directory so the tests never touch the user's profiles.
                string appDir=Directory.CreateDirectory(Path.Combine(dir,"プロファイル 試験")).FullName;
                string appPath=Path.Combine(appDir,"WindowShot.exe");
                File.Copy(args[0],appPath);
                Task<int> Profile(string options) => Run(appPath,options);
                string settings=" --process TestCards --title \"試験ウィンドウ A\" --delay-ms 200";
                string profileA="--profile \"案件 A\" ", profileB="--profile \"案件 B\" ";
                string dirA=Path.Combine(appDir,"Profiles","案件 A"), dirB=Path.Combine(appDir,"Profiles","案件 B");
                Check(await Profile("--create-profile \"案件 A\""+settings+" --exe \""+Application.ExecutablePath+"\"")==0 &&
                    await Profile("--create-profile \"案件 B\""+settings)==0,"create two profiles for the same app");
                Check(await Profile(profileA+"--out \"確認 分\"")==0 && Directory.GetFiles(Path.Combine(dirA,"Captures","確認 分"),"*.png").Length==1,"capture in a profile subfolder");
                string shared=@"グループ\共通.txt";
                string learn="--learn \""+shared+"\" --steps "+steps, replay="--replay \""+shared+"\"";
                string logA=Path.Combine(dirA,"Routes",shared), logB=Path.Combine(dirB,"Routes",shared);
                File.WriteAllBytes(Path.Combine(dirA,"Captures","使用中"),Array.Empty<byte>());
                Check(await Profile(profileA+"--out 使用中 "+learn)!=0 && clicks==4 && !File.Exists(logA),"reject unusable output before input");
                Check(await Profile(profileA+learn)==0 && clicks==5 && File.Exists(logA+".002.png"),"learn in profile A");
                Check(await Profile(profileA+replay)==0 && clicks==6,"replay profile A with checkpoints");
                Check(await Profile(profileB+replay)!=0 && clicks==6 && !File.Exists(logB),"never fall back to another profile");
                Check(await Profile(profileB+learn)==0 && clicks==7 && File.Exists(logB) && File.Exists(logB+".002.png"),"same log name in profile B");
                Check(Directory.GetFiles(Path.Combine(dirA,"Captures"),"*.png").Length==4 &&
                    Directory.GetFiles(Path.Combine(dirB,"Captures"),"*.png").Length==1,"separate route captures");
                var profileRecording=Profile(profileA+"--record 実操作.txt --duration-ms 3300");
                await Task.Delay(750);
                Check(await Profile(profileB+"--learn 同時.txt --steps \"wait 50\"")!=0 &&
                    !File.Exists(Path.Combine(dirB,"Routes","同時.txt")),"block concurrent profile operations");
                Check(await Capture(flags+"--replay "+route)==0 && clicks==8,"legacy input for profile recording");
                Check(await profileRecording==0 && File.Exists(Path.Combine(dirA,"Routes","実操作.txt")),"record in profile A");
                Check(await Profile(profileA+"--replay 実操作.txt")==0 && clicks==9,"replay live profile recording");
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
