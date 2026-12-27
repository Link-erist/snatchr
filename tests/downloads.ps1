$ErrorActionPreference='Stop'
$dir=Join-Path $env:TEMP ('snatchr-tests-'+[guid]::NewGuid())
New-Item -ItemType Directory "$dir\tools" | Out-Null
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
@'
using System;
class Engine {
 static int Main(string[] args) {
   var url=args[args.Length-1];
   if(Array.IndexOf(args,"--flat-playlist")>=0){
     for(int i=0;i<8;i++) Console.WriteLine("{\"url\":\"https://www.youtube.com/shorts/"+i+"/\"}");
     return 0;
   }
   if(Array.IndexOf(args,"--print")>=0){if(System.IO.File.Exists("cached.flag"))return 1; System.Threading.Thread.Sleep(300); Console.WriteLine("20250101|65");return 0;}
   Console.WriteLine("PROGRESS: 33.3%| 1.5MiB/s| 00:10|1572864");
   for(int i=0;i<400 && !System.IO.File.Exists("release.flag") &&
     !(System.IO.File.Exists("first.flag") && (url.EndsWith("/1")||url.EndsWith("/2")));i++)
     System.Threading.Thread.Sleep(50);
   if(url.EndsWith("/2") && !System.IO.File.Exists("retry.flag")){
     System.IO.File.WriteAllText("retry.flag","");Console.Error.WriteLine("ERROR: simulated failure");return 1;
   }
   return 0;
 }
}
'@ | Set-Content "$dir\engine.cs"
& $compiler /nologo "/out:$dir\tools\yt-dlp.exe" "$dir\engine.cs"
(Get-Content -Encoding UTF8 -Raw Snatchr.cs).Replace('sealed class SnatchrWindow','sealed partial class SnatchrWindow') | Set-Content -Encoding UTF8 "$dir\app.cs"
@'
using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Collections.Generic;
internal sealed partial class SnatchrWindow {
 [STAThread] public static void Main(){
  Application.EnableVisualStyles();
  var w=new SnatchrWindow(true);
  w.firstShow=false;
  w.ShowInTaskbar=false;
  w.StartPosition=FormStartPosition.Manual;w.Location=new Point(-8000,-8000);
  w.Shown+=async delegate{
   try{await w.Tests();}
   catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
   finally{w.quitting=true;w.Close();}
  };
  Application.Run(w);
 }
 void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
 void Snapshot(string name){
   using(var b=new Bitmap(Width,Height)){DrawToBitmap(b,new Rectangle(0,0,Width,Height));b.Save(name+".png");}
 }
 async Task WaitUntil(Func<bool> condition){
  for(int i=0;i<200&&!condition();i++)await Task.Delay(50);
  if(!condition())throw new TimeoutException();
 }
 async Task Tests(){
  string typedFolder = Path.Combine(Path.GetTempPath(), "Snatchr typed destination");
  folder.Text = "\"" + typedFolder + "\"";
  Check(folder.Focus() && ProcessDialogKey(Keys.Enter), "Enter commits a typed folder from the focused field");
  using (var reloaded = new SnatchrWindow(true))
   Check(reloaded.folder.Text == typedFolder, "typed folder persists across app launches");
  string pickedFolder = Path.Combine(Root, "picked");
  Directory.CreateDirectory(pickedFolder);
  SaveSelectedFolder(pickedFolder);
  using (var reloaded = new SnatchrWindow(true))
   Check(reloaded.folder.Text == pickedFolder, "folder picker selection persists across app launches");
  var duplicateChoice = new Choice(1080, "1080p", "1080p", 0);
  File.WriteAllText(Path.Combine(pickedFolder, "Video by same author.mp4"), "existing");
  for (int i = 2; i <= 4; i++)
  {
   string title = EnqueueDownload(new Media { Title = "Video by same author", Link = "https://example.org/" + i },
    duplicateChoice, pickedFolder, false);
   var job = pending.Dequeue();
   Check(title == "Video by same author (" + i + ")" && job.Row.Text == title &&
    DownloadArguments(job).SkipWhile(arg => arg != "-o").Skip(1).First() == title + ".%(ext)s",
    "same-author job " + i + " has a unique matching title and filename");
  }
  list.Items.Clear();
  var reelProfile = new Uri("https://www.facebook.com/page/reels/");
  var seenReels = new HashSet<string>();
  var reelRows = new[] {"20261201", "", "20261215", ""}.Select((date, index) =>
   CreateUploadRow(new Dictionary<string, object> {
    {"id", index.ToString()}, {"url", "https://www.facebook.com/reel/" + index + "/"},
    {"page_name", "Page"}, {"upload_date", date}
   }, reelProfile, "Facebook", seenReels)).ToArray();
  FinalizeReelTitles(reelRows);
  Check(reelRows.Select(row => row.Text).SequenceEqual(new[] {"Page - #4", "Page - #3", "Page - #2", "Page - #1"}),
   "reel numbering uses reverse scan order regardless of dates");
  var reel = CreateUploadRow(new Dictionary<string, object> {
   {"id", "111"}, {"url", "https://www.facebook.com/reel/111/"}, {"title", "Page: 100% - #1"}
  }, new Uri("https://www.facebook.com/page/reels/"), "Facebook", new HashSet<string>());
  var reelDownload = new Download { Media = (Media)reel.Tag, Choice = new Choice(-1, "Best", "Best", 0, true), Folder = "." };
  Check(reel.Text == "Page_ 100% - #1" &&
   DownloadArguments(reelDownload).SkipWhile(arg => arg != "-o").Skip(1).First() == "Page_ 100%% - #1.%(ext)s",
   "Browse Uploads title matches download filename");
  Check(maxDownloads==5,"default limit");
  var choice=new Choice(720,"720p","720p",0);
  for(int i=0;i<13;i++)EnqueueDownload(new Media{Title="Sample "+i,Link="https://example.org/"+i},choice,Root,false);
  DownloadAll();
  EnqueueDownload(new Media{Title="Manual",Link="https://example.org/15"},choice,Root,false);
  await WaitUntil(()=>running.All(j=>j.Speed>0));
  Check(running.Count==5&&pending.Count==1&&scheduled.Count==8,"5 concurrent and queue snapshot");
  Check(running.All(j=>j.Speed>0&&j.Row.SubItems[4].Text=="00:10"),"progress speed ETA");
  Snapshot("jobs");
  foreach(float factor in new[]{1.25f,1.5f}){
    Scale(new SizeF(factor,factor));
    Check(downloads.Columns.Cast<ColumnHeader>().Sum(c=>c.Width)<=downloads.ClientSize.Width &&
          clearDone.Right<=clearDone.Parent.ClientSize.Width,"scaled list "+factor);
    Scale(new SizeF(1/factor,1/factor));
  }
  var canceled=running.First(j=>j.Media.Title=="Sample 0");
  canceled.Row.Selected=true;CancelSelectedDownload();
  await WaitUntil(()=>!running.Contains(canceled));
  Check(!running.Contains(canceled)&&running.Count==5&&canceled.Row.SubItems[2].Text=="Canceled","cancel and refill");
  BeginInvoke((MethodInvoker)delegate{
    var panel=Application.OpenForms.Cast<Form>().Single(f=>f.Text=="Snatchr Settings").Controls[0];
    var settingsRow=((TableLayoutPanel)panel).GetControlFromPosition(0,4);
    var counter=settingsRow.Controls[1].Controls[0];
    using(var bmp=new Bitmap(panel.Width,panel.Height)){
      panel.DrawToBitmap(bmp,panel.ClientRectangle);bmp.Save("settings.png");
    }
    var more=counter.Controls.OfType<Button>().Single(b=>b.Text=="+");
    for(int i=0;i<5;i++)more.PerformClick();
    settingsRow.Controls.OfType<Button>().Single(b=>b.Text=="Apply").PerformClick();
  });
  uploadScan=new System.Threading.CancellationTokenSource();
  ShowSessionSettings();
  uploadScan.Dispose();uploadScan=null;
  Check(running.Count==10&&File.ReadAllLines(Settings)[2]=="10","raise limit and save");
  maxDownloads=5;StartAvailable();Check(running.Count==10,"lower without interrupt");
  File.WriteAllText("first.flag","");await WaitUntil(()=>running.Count==8);
  var failed=downloads.Items.Cast<ListViewItem>().Select(r=>(Download)r.Tag).Single(j=>j.Row.SubItems[2].Text=="Failed");
  Check(clearDone.Enabled&&running.Count>0,"mixed states");
  ClearCompleted();
  Check(failed.Row.ListView==downloads&&canceled.Row.ListView==downloads&&downloads.Items.Count==running.Count+2&&pending.Count==1,"clear completed only");
  InvokeDownloadAction(failed);
  File.WriteAllText("release.flag","");await WaitUntil(()=>running.Count==0);
  Check(failed.Completed&&pending.Count==1&&scheduled.Count==0,"retry and drain");
  Controls.OfType<FlowLayoutPanel>().First().Controls.OfType<Button>().First(b=>b.Text=="Browse Uploads").PerformClick();
  await Task.Delay(150);
  var target=new Uri("https://www.youtube.com/@demo");
  var seen=new HashSet<string>();
  for(int i=0;i<103;i++){
    var d=new Dictionary<string,object>{{"url","https://www.youtube.com/watch?v="+i},{"title","Clip "+i},{"upload_date",i==0?"":i==1?"20260102":"20260101"}};
    allUploads.Add(CreateUploadRow(d,target,"YouTube",seen));
  }
  FilterUploads(true);
  Check(uploadRows.Count==103&&uploadRows[0]==allUploads[1]&&uploads.Items.Count==100,"newest first and paging");
  checkedUploads.Add(allUploads[1]);uploadPage=1;ShowUploadPage();
  Check(uploads.Items.Count==3&&checkedUploads.Count==1,"page selection");
  fromDate.Value=toDate.Value=new DateTime(2026,1,1);fromDate.Checked=toDate.Checked=true;

  Check(uploadRows.Count==101&&checkedUploads.Count==0,"inclusive dates and hidden selection");
  fromDate.Checked=toDate.Checked=false;dateOrder.SelectedIndex=1;
  Check(uploads.Columns[2].Width==0,"empty duration hidden");
  var lookup=new Queue<ListViewItem>(allUploads.Take(4));
  dateRequest=new System.Threading.CancellationTokenSource();
  var workers=Enumerable.Range(0,4).Select(i=>LookupDatesAsync(target,lookup,dateRequest)).ToArray();
  Check(lookup.Count==0&&workers.All(t=>!t.IsCompleted),"four overlapping date requests");
  await Task.WhenAll(workers);
  Check(uploads.Columns[2].Width>0&&allUploads[0].SubItems[2].Text=="1:05","duration from metadata");
  dateRequest.Dispose();dateRequest=null;
  Check(uploadRows.Count==103&&uploadRows[0]==allUploads[0],"date lookup and oldest first");

  await Task.Delay(150);Snapshot("browse");
  profile.Text="https://www.youtube.com/@example";
  await ScanUploadsAsync();
  Check(allUploads.Count==8&&allUploads.All(r=>r.SubItems[2].Text=="1:05"),"scan metadata workers drain");
  File.WriteAllText("cached.flag","");
  await ScanUploadsAsync();
  Check(allUploads.Count==8&&allUploads.All(r=>r.SubItems[2].Text=="1:05"),"rescan preserves duration");
  using(var saved=new SnatchrWindow(true)){Check(saved.maxDownloads==10,"reload limit");}
 }
}
'@ | Set-Content "$dir\tests.cs"
& $compiler /nologo /main:SnatchrWindow '/resource:assets/Snatchr.ico,Snatchr.ico' '/resource:assets/snatchr.png,Snatchr.png' "/out:$dir\tests.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll "$dir\app.cs" "$dir\tests.cs"
if($LASTEXITCODE){throw 'compile failed'}
Write-Output $dir
$images=(Resolve-Path dist).Path
Push-Location $dir
try { & .\tests.exe; if($LASTEXITCODE){throw 'Tests failed'} } finally { Get-ChildItem -Filter *.png | Copy-Item -Destination $images; Pop-Location }
