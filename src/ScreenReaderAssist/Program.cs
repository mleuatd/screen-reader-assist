namespace ScreenReaderAssist;
internal static class Program
{
    // Vertical manga text often confuses a horizontal-line recognizer.
    // Keep glyphs upright, reflow each detected vertical column left-to-right,
    // then recognize that horizontal strip using the same offline Japanese model.
    internal static async Task<string> RecognizeMangaAsync(OcrService ocr,System.Drawing.Bitmap bmp)
    {
        static int Japanese(string s)=>s.Count(c=>c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff');
        var columns=new List<System.Drawing.Rectangle>();
        var rows=new List<System.Drawing.Rectangle>();
        int w=bmp.Width,h=bmp.Height;
        var counts=new int[w];
        // Ignore long uninterrupted borders and panel rules before column projection.
        var ink=new bool[w,h];
        for(int x=0;x<w;x++)for(int y=0;y<h;y++){var c=bmp.GetPixel(x,y);ink[x,y]=c.R+c.G+c.B<330;}
        for(int y=0;y<h;y++)for(int x=0;x<w;){if(!ink[x,y]){x++;continue;}int a=x;while(x<w&&ink[x,y])x++;if(x-a>=Math.Max(35,w/2))for(int i=a;i<x;i++)ink[i,y]=false;}
        for(int x=0;x<w;x++)for(int y=0;y<h;){if(!ink[x,y]){y++;continue;}int a=y;while(y<h&&ink[x,y])y++;if(y-a>=Math.Max(35,h/2))for(int i=a;i<y;i++)ink[x,i]=false;}
        for(int x=0;x<w;x++)for(int y=2;y<h-2;y++){
            if(ink[x,y])counts[x]++;
        }
        for(int x=2;x<w-2;){
            if(counts[x]<Math.Max(2,h/80)){x++;continue;}
            int left=x;while(x<w-2&&counts[x]>=Math.Max(2,h/80))x++;
            int right=x,top=h,bottom=0;
            for(int xx=left;xx<right;xx++)for(int y=2;y<h-2;y++){
                if(ink[xx,y]){top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
            }
            if(right-left>=5&&bottom-top>=1.2*(right-left))
                columns.Add(System.Drawing.Rectangle.FromLTRB(left,top,right,bottom+1));
        }
        // Compare occupied horizontal bands and vertical bands before invoking OCR.
        // A wide row containing several characters is stronger evidence than a
        // column formed by coincidentally aligned character strokes.
        for(int y=2;y<h-2;){
            bool RowInk(int yy){int n=0;for(int x=2;x<w-2;x++)if(ink[x,yy])n++;return n>=Math.Max(2,w/80);}
            if(!RowInk(y)){y++;continue;}
            int top=y;while(y<h-2&&RowInk(y))y++;
            int left=w,right=0;
            for(int yy=top;yy<y;yy++)for(int x=2;x<w-2;x++)if(ink[x,yy]){left=Math.Min(left,x);right=Math.Max(right,x);}
            if(y-top>=5&&right-left>=2.5*(y-top))rows.Add(System.Drawing.Rectangle.FromLTRB(left,top,right+1,y));
        }
        int horizontalInk=rows.Sum(r=>r.Width*r.Height);
        int verticalInk=columns.Where(c=>c.Height>=2*c.Width).Sum(c=>c.Width*c.Height);
        int tallColumns=columns.Count(c=>c.Height>=2*c.Width);
        bool wideSingleRow=rows.Count==1 && rows[0].Width>=rows[0].Height*4 && rows[0].Width>=w*.45;
        bool clearlyHorizontal=wideSingleRow || (horizontalInk>0 && (tallColumns==0 || (rows.Count*2<=tallColumns && horizontalInk>verticalInk*1.65)));
        if(clearlyHorizontal){
            string horizontal=await ocr.RecognizeAsync(bmp,true);
            if(Japanese(horizontal)>=2)return horizontal;
        }
        string vertical="";
        int verticalColumns=0, successfulColumns=0, expectedGlyphs=0;
        if(columns.Count>0){
            int typical=columns.Max(c=>c.Width);
            foreach(var col in columns.Where(c=>c.Width>=typical*.55).OrderByDescending(c=>c.X).Take(8)){
                // Split using horizontal blank rows, then center each upright crop.
                var glyphs=new List<System.Drawing.Rectangle>();
                int y=col.Top;
                bool Ink(int yy){for(int x=col.Left;x<col.Right;x++){if(ink[x,yy])return true;}return false;}
                while(y<col.Bottom){
                    if(!Ink(y)){y++;continue;}
                    int top=y;while(y<col.Bottom&&Ink(y))y++;
                    if(glyphs.Count>0&&top-glyphs[^1].Bottom<=Math.Max(1,col.Width/7)&&y-glyphs[^1].Top<=col.Width*1.35){
                        var last=glyphs[^1];glyphs[^1]=System.Drawing.Rectangle.FromLTRB(col.Left,last.Top,col.Right,y);
                    }else glyphs.Add(System.Drawing.Rectangle.FromLTRB(col.Left,top,col.Right,y));
                }
                if(glyphs.Count<1||glyphs.Count>40)continue;
                verticalColumns++; expectedGlyphs+=glyphs.Count;
                int cell=Math.Max(40,col.Width*3),pad=12;
                using var strip=new System.Drawing.Bitmap(cell*glyphs.Count+pad*2,cell+pad*2);
                using(var g=System.Drawing.Graphics.FromImage(strip)){
                    g.Clear(System.Drawing.Color.White);
                    for(int i=0;i<glyphs.Count;i++){
                        var a=glyphs[i];double scale=Math.Min((cell-4.0)/a.Width,(cell-4.0)/a.Height);
                        int dw=(int)(a.Width*scale),dh=(int)(a.Height*scale);
                        using var clean=bmp.Clone(a,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        for(int xx=0;xx<a.Width;xx++)for(int yy=0;yy<a.Height;yy++){var pixel=clean.GetPixel(xx,yy);if(!ink[a.X+xx,a.Y+yy] && pixel.R+pixel.G+pixel.B<330)clean.SetPixel(xx,yy,System.Drawing.Color.White);}
                        g.DrawImage(clean,new System.Drawing.Rectangle(pad+i*cell+(cell-dw)/2,pad+(cell-dh)/2,dw,dh));
                    }
                }
                var line=await ocr.RecognizeAsync(strip,true);
                if(Japanese(line)>0){vertical+=line.Trim();successfulColumns++;}
            }
        }
        // Avoid a second whole-image inference when the geometry and coverage
        // agree. This also prevents an unordered whole-image result overriding
        // the explicitly ordered columns.
        if(!clearlyHorizontal && tallColumns>0 && (rows.Count>=tallColumns || verticalInk>horizontalInk*1.25) && successfulColumns==verticalColumns
            && verticalColumns>0 && Japanese(vertical)>=Math.Max(2,expectedGlyphs))return vertical;
        // Normal OCR remains useful for horizontal text and already-correct crops.
        string normal=await ocr.RecognizeAsync(bmp,true);
        // Whole-image OCR can return the same characters in left-to-right order.
        // Prefer the explicit column sequence when all detected columns were recognized.
        string best=(verticalColumns>=2 && successfulColumns==verticalColumns && Japanese(vertical)>=Math.Max(2,Japanese(normal)*0.75)) || Japanese(vertical)>Japanese(normal)?vertical:normal;
        if(Japanese(best)<2 && w<=1000 && h<=1000){
            using var enlarged=new System.Drawing.Bitmap(w*2+32,h*2+32);
            using(var g=System.Drawing.Graphics.FromImage(enlarged)){g.Clear(System.Drawing.Color.White);g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;g.DrawImage(bmp,16,16,w*2,h*2);}
            string retry=await ocr.RecognizeAsync(enlarged,true);
            if(Japanese(retry)>Japanese(best))best=retry;
        }
        return Japanese(best)>0?best:"";
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if(args.Length==1 && args[0]=="--manga-ocr-server")
        {
            using var input=new StreamReader(Console.OpenStandardInput(),System.Text.Encoding.ASCII);
            using var output=new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)){AutoFlush=true};
            using var ocr=new OcrService();
            string? request;
            while((request=input.ReadLine())!=null){
                try {
                    using var stream=new MemoryStream(Convert.FromBase64String(request));
                    using var bmp=new System.Drawing.Bitmap(stream);
                    string result=RecognizeMangaAsync(ocr,bmp).GetAwaiter().GetResult();
                    output.WriteLine("OK:"+Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(result)));
                }catch(Exception){output.WriteLine("ERR");}
            }
            return;
        }
        if(args.Length==1 && args[0]=="--manga-ocr")
        {
            try
            {
                using var input=new StreamReader(Console.OpenStandardInput(),System.Text.Encoding.ASCII);
                using var output=new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false));
                var data=Convert.FromBase64String(input.ReadToEnd());
                using var stream=new MemoryStream(data);
                using var bmp=new System.Drawing.Bitmap(stream);
                using var ocr=new OcrService();
                output.Write(RecognizeMangaAsync(ocr,bmp).GetAwaiter().GetResult());
                output.Flush();
            }
            catch(Exception) { Environment.ExitCode=1; }
            return;
        }
        if(args.Length==1 && args[0]=="--magnifier")
        {
            MagnifierSession.Run();
            return;
        }
        bool companion=args.Length>0 && args[0]=="--magnifier-owner";
        using var owner=companion ? MagnifierSession.OpenOwner(args) : null;
        if(companion && owner is null) return;
        DiagnosticLog.Info("起動","プロセス開始。実行フォルダーからログ記録を開始します。");
        // Repair before the single-instance mutex and before constructing MainForm:
        // even a terminated/obsolete process can leave the fullscreen transform behind.
        bool explicitRepair=args.Any(x=>string.Equals(x,"--reset-display",StringComparison.OrdinalIgnoreCase));
        var recovery=explicitRepair?MagnificationRecovery.ExplicitReset():MagnificationRecovery.OnStartup();
        DiagnosticLog.Info("画面復旧",$"状態={recovery.Status}。{recovery.Detail}");
        if(explicitRepair)
        {
            ApplicationConfiguration.Initialize();
            MessageBox.Show(recovery.Successful?"画面表示の初期化を確認しました。":$"画面表示を初期化できませんでした。{recovery.Detail}",
                "画面表示の復旧");
            return;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(_,e)=>DiagnosticLog.Error("UIスレッド例外",e.Exception);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>
        {
            if(e.ExceptionObject is Exception ex) DiagnosticLog.Error("未処理例外",ex);
            else DiagnosticLog.Warn("未処理例外","Exception以外の未処理エラー");
        };
        TaskScheduler.UnobservedTaskException+=(_,e)=>
        {
            DiagnosticLog.Error("非同期処理の未観測例外",e.Exception);
            e.SetObserved();
        };
        try
        {
            ApplicationConfiguration.Initialize();
            using var singleton=new Mutex(true,"Local\\ScreenReaderAssist-SingleInstance",out bool first);
            if(!first)
            {
                DiagnosticLog.Warn("二重起動","別プロセスが既に起動しています。追加のEXEは終了します。");
                if(!companion) MessageBox.Show("アプリはすでに起動しています。時計の近くの通知領域にあるアイコンから設定を開けます。",
                    "Screen Reader Assist");
                return;
            }
            DiagnosticLog.Info("起動","単一起動確認成功。設定と音声エンジンを初期化します。");
            var form=new MainForm();
            using var ownerTimer=new System.Windows.Forms.Timer { Interval=250 };
            if(owner is not null)
            {
                ownerTimer.Tick+=(_,_)=>{
                    if(MagnifierSession.OwnerExited(owner))
                    {
                        ownerTimer.Stop();
                        form.QuitWithMagnifier();
                    }
                };
                ownerTimer.Start();
            }
            Application.Run(form);
            DiagnosticLog.Info("終了","メッセージループを終了しました。");
        }
        catch(Exception ex)
        {
            DiagnosticLog.Error("起動失敗",ex);
            MessageBox.Show("起動エラーが発生しました。EXEと同じフォルダーのScreenReaderAssist.logを確認してください。",
                "Screen Reader Assist");
        }
    }
}
