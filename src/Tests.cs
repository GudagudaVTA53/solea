#if TEST
using System; using System.Drawing; using System.Drawing.Imaging; using System.IO; using System.Windows.Forms; using System.Collections.Generic;
namespace DoHieuNang { static class Tests {
  static int bad; static void Ok(string n,bool b){Console.WriteLine((b?"ok   ":"FAIL ")+n); if(!b)bad++;}
  public static int Run(string[] a){
    var cfg=new Settings(); string f=Path.GetFullPath("t_dien.csv"); File.Delete(f); File.Delete("t_dien-hieunang.csv");
    var boot=new DateTime(2026,12,24,18,0,0); var en=new EnergyMeter(cfg,boot,f); var t=new DateTime(2026,12,24,23,0,0); en.Now=()=>t;
    for(int i=0;i<7200;i++){ en.Add(395,1); t=t.AddSeconds(1);} // 1h trước + 1h sau nửa đêm
    double wall=(395+45)/0.88; // 500 W
    Ok("wall 500W",Math.Abs(en.WallWatts(395)-500)<1e-6);
    Ok("ngày 24 = 0.5kWh",Math.Abs(en.Day(new DateTime(2026,12,24)).Total-500)<0.5);
    Ok("ngày 25 = 0.5kWh",Math.Abs(en.Day(new DateTime(2026,12,25)).Total-500)<0.5);
    Ok("phiên = 1kWh",Math.Abs(en.Session.Total-1000)<0.5);
    en.Add(395,3600); Ok("bỏ khoảng ngủ",Math.Abs(en.Session.Total-1000)<0.5);
    en.Save(); var e2=new EnergyMeter(cfg,boot.AddSeconds(1),f); Ok("mở lại cùng phiên",Math.Abs(e2.Session.Total-1000)<0.5);
    var e3=new EnergyMeter(cfg,boot.AddDays(1),f); Ok("bật máy mới: phiên về 0, ngày giữ",e3.Session.Total==0&&e3.Day(new DateTime(2026,12,24)).Total>499);
    Ok("thứ 2 của CN 27/12",EnergyMeter.Monday(new DateTime(2026,12,27))==new DateTime(2026,12,21)&&EnergyMeter.Monday(new DateTime(2026,12,28))==new DateTime(2026,12,28));
    Ok("tổng 2 ngày = 1kWh",Math.Abs(e2.Range(new DateTime(2026,12,21),new DateTime(2026,12,27)).Total-1000)<0.5);
    { var u=new Snapshot{RamUsed=32,RamTotal=64,Cpu=new Device{Label="CPU",Load=20,Temp=50}}; u.Gpus.Add(new Device{Label="GPU1",Load=80,Temp=70}); u.Gpus.Add(new Device{Label="GPU2",Load=10,Temp=41}); var q=new DateTime(2026,12,24,20,0,0); e2.Now=()=>q;
      for(int i=0;i<100;i++)e2.AddUsage(u,90,10); q=new DateTime(2026,12,25,20,0,0); u.Cpu.Load=60;u.Cpu.Temp=82; for(int i=0;i<300;i++)e2.AddUsage(u,0,10);
      var w=e2.RangeUsage("CPU",new DateTime(2026,12,21),new DateTime(2026,12,27)); Ok("CPU TB có trọng số = 50%",Math.Abs(w.Average.Value-50)<1e-6&&w.MaxTemp==82);
      Ok("FPS chỉ tính lúc chơi",Math.Abs(e2.RangeUsage("FPS",new DateTime(2026,12,1),new DateTime(2026,12,31)).Average.Value-90)<1e-6);
      e2.Save(); var e4=new EnergyMeter(cfg,boot,f); Ok("lưu/mở lại hiệu năng",Math.Abs(e4.RangeUsage("CPU",new DateTime(2026,12,24),new DateTime(2026,12,25)).Average.Value-50)<0.01);}
    var fp=new FpsReader(); fp.Feed("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartTime,MsBetweenPresents,MsInPresentAPI");
    for(int i=0;i<500;i++) fp.Feed("game.exe,42,0x1,DXGI,0,0,1,Hardware: Independent Flip,1.0,6.9444,NA");
    fp.Feed("a,b.exe,43,0x1,DXGI,0,0,1,x,1.0,16.6667,NA");
    Ok("fps 144",Math.Abs(fp.ForPid(42)-144)<0.5); Ok("tên có phẩy",Math.Abs(fp.ForPid(43)-60)<0.5); Ok("pid lạ = 0",fp.ForPid(1)==0);
    var gd=new GameDetector(cfg,fp); for(int i=0;i<3;i++)gd.Update(42,"game",144,IntPtr.Zero); Ok("nhận game",gd.Playing);
    gd.Update(42,"game",0,IntPtr.Zero); Ok("loading vẫn giữ",gd.Playing); gd.Update(7,"chrome",60,IntPtr.Zero); Ok("alt-tab chrome tắt",!gd.Playing);
    for(int i=0;i<9;i++)gd.Update(7,"chrome",60,IntPtr.Zero); Ok("chrome không là game",!gd.Playing);
    var x=new System.Xml.XmlDocument(); x.LoadXml(AutoStart.Xml("C:\\Users\\A & B\\Desktop\\DoHieuNang.exe","S-1-5-21")); Ok("task xml",true);
    var s=new Snapshot{RamUsed=27.4,RamTotal=63.8,Cpu=new Device{Label="CPU",Name="Intel Core i5-13400F",Temp=62,Load=38,Clock=4589,Power=71}};
    s.Gpus.Add(new Device{Label="GPU1",Name="NVIDIA GeForce RTX 3060",Temp=71,Load=97,Clock=1927,Power=168,VramUsed=7.4f,VramTotal=12}); s.Gpus.Add(new Device{Label="GPU2",Name="NVIDIA GeForce RTX 3060",Temp=84,Load=3,Clock=210,Power=14,VramUsed=11.6f,VramTotal=12});
    using(var o=Overlay.Render(s,144,18,true,true)) using(var b=new Bitmap(o.Width+40,o.Height+40)) using(var g=Graphics.FromImage(b)){ using(var br=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,b.Width,b.Height),Color.SkyBlue,Color.DarkOliveGreen,45f)) g.FillRectangle(br,0,0,b.Width,b.Height); g.DrawImage(o,20,20); b.Save("overlay.png",ImageFormat.Png);}
    if(Array.IndexOf(a,"form")>=0){
      var sr=new SensorReader(e2); sr.Latest=s; e2.Now=()=>new DateTime(2026,12,25,20,0,0); cfg.Mode=OverlayMode.Off; if(File.Exists("real.csv")){File.Copy("t_dien-hieunang.csv","real-hieunang.csv",true); e2=new EnergyMeter(cfg,boot,Path.GetFullPath("real.csv")); e2.Now=()=>new DateTime(2026,12,26,4,45,0);}
      var m=new MainForm(false,true,cfg,e2,sr,fp); var tm=new Timer{Interval=3000}; tm.Tick+=(q,w)=>{ tm.Stop(); using(var b=new Bitmap(m.Width,m.Height)){m.DrawToBitmap(b,new Rectangle(0,0,m.Width,m.Height)); b.Save("form.png",ImageFormat.Png);} };
      var t3=new Timer{Interval=5000}; t3.Tick+=(q,w)=>{t3.Stop(); foreach(Control p in m.Controls) foreach(Control k in p.Controls) if(k is TrackBar) ((TrackBar)k).Value=32;}; t3.Start(); var t2=new Timer{Interval=9000}; t2.Tick+=(q,w)=>m.Close(); tm.Start(); t2.Start(); m.ShowPage(Array.IndexOf(a,"sum")>=0); Application.Run(m); }
    Console.WriteLine("lỗi: "+bad); return bad; } } }
#endif
