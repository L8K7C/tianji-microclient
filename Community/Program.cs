
using System.Security.Cryptography;
using System.Text;
using Tianji.Core;
using Tianji.UI;

namespace Tianji;
internal static class Program {
 internal static AppConfig Config {get;private set;}=new();
 internal static RocoApi Api {get;private set;}=null!;
 internal static bool QuitOnGameClose;
 internal static bool GameSessionActive;
 internal static int InstanceSlot=>AppConfig.InstanceSlot;
 internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
 internal static void ShowStartupFailure(string stage,Exception error)=>MessageBox.Show(stage+"："+error.Message,"天机社区版");
 [STAThread] private static void Main(string[] args){
  Environment.SetEnvironmentVariable("TIANJI_NATIVE_RULES","managed");
  ApplicationConfiguration.Initialize();
  Config=new AppConfig();
  Api=new RocoApi(Config);
  if(args.Contains("--capture")){
   string dir=Path.Combine(AppContext.BaseDirectory,"preview");
   Directory.CreateDirectory(dir);
   void Capture(Form form,string name){
    form.StartPosition=FormStartPosition.Manual;
    form.Location=new Point(-16000,-16000);
    form.ShowInTaskbar=false;
    form.Opacity=0;
    form.Shown+=(_,_)=>form.BeginInvoke(()=>{
     try{
      using var bitmap=new Bitmap(form.Width,form.Height);
      form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));
      bitmap.Save(Path.Combine(dir,name),System.Drawing.Imaging.ImageFormat.Png);
     }finally{form.Close();}
    });
    Application.Run(form);
   }
   using(var launcher=new LauncherForm(){DebugState="community",ScaleOverride=1f})Capture(launcher,"launcher.png");
   using(var game=new GameForm(new LoginTicket("0","0","","","",""),true)){
    game.PrepareSnapshot();Capture(game,"main.png");
   }
   return;
  }
  if(args.Contains("--preview")){
   using var main=new GameForm(new LoginTicket("0","0","","","",""),chromeOnly:true);
   main.PrepareSnapshot();
   Application.Run(main);
  }else {
   // Same lifetime as the original client: closing the launcher after Show(game)
   // must not end the UI message loop. The original game closes the process itself.
   using var launcher = new LauncherForm();
   launcher.FormClosed += (_, _) => {
    if (!QuitOnGameClose) Application.Exit();
   };
   launcher.Show();
   if (!launcher.IsDisposed || GameSessionActive) Application.Run();
  }
 }
}
