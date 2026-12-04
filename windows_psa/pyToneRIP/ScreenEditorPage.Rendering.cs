using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using pyToneRIP.Models;
using pyToneRIP.RipCore;
using pyToneRIP.Shared;
using pyToneRIP.Services;

namespace pyToneRIP
{
    public sealed partial class ScreenEditorPage
    {
        private readonly DispatcherTimer renderTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(120)};
        private CancellationTokenSource preparationCancel=new CancellationTokenSource(),viewCancel;
        private bool timerWired,rendering,pending,stopped;
        private int sceneRevision,quadRevision;
        private string validDesignKey;
        private List<string> quadTexts=new List<string>();
        private bool separateQuad;
        private ushort[] photoGray;
        private int photoWidth,photoHeight;
        private double regionMm=24,centerX,centerY,microZoom=8;
        private CanvasBitmap macroBitmap,microBitmap;
        private byte[][] microCodes;
        private int codeLeft,codeTop,codeWidth,codeHeight;
        private double bitmapCenterX,bitmapCenterY,bitmapWidthMm,bitmapHeightMm,microBitmapCenterX,microBitmapCenterY;
        private double rasterDx=720,rasterDy=720;
        private double[] frameDrops;
        private byte[][] framePalette;
        private bool[] frameVisible;
        private readonly Dictionary<string,PreparedScreen> preparedScreens=new Dictionary<string,PreparedScreen>();
        private ScreenEditorGpuRenderer editorGpu;
        // Keep the established CPU path until the integrated GPU regressions
        // are resolved; isolated shader timings did not validate the whole editor.
        private bool editorGpuFailed=true;
        private sealed class PreparedScreen
        {
            internal ScreenInspection Inspection;
            internal ScreenInspectionSampler Sampler;
            internal ScreenViewportCache Cache;
            internal ScreenEditorTileCache NativeTiles;
            internal ScreenInspectionSampler ViewSampler;
            internal Func<int,int,int,ushort> Source;
            internal int Scene=-1;
            internal long LastUsed;
        }
        private void ScheduleDesign()
        {
            if(loading||stopped||AngleInteractionActive)return;StopPlayback();
            // Losing focus, returning to an equivalent 90-degree orientation, or renaming a preset is not a new design.
            try {if(DesignKey(Snapshot())==validDesignKey){ApplyButton.IsEnabled=SaveButton.IsEnabled=ExportButton.IsEnabled=true;Wheel.Invalidate();return;}}catch(Exception) { }
            StatusText.Text=L("Preparing");BusyRing.IsActive=true;
            preparationCancel.Cancel();preparationCancel.Dispose();preparationCancel=new CancellationTokenSource();validDesignKey=null;ApplyButton.IsEnabled=SaveButton.IsEnabled=ExportButton.IsEnabled=false;ScheduleView(true);
        }
        private void ScheduleInput(){if(loading||stopped)return;StopPlayback();sceneRevision++;ScheduleView(true);}
        private void ScheduleView(bool replaceInput=false)
        {
            if(loading||stopped)return;if(AngleInteractionActive){angleViewPending=true;return;}StopPlayback();if(replaceInput)viewCancel?.Cancel();pending=true;
            if(!timerWired){renderTimer.Tick+=(s,e)=>{renderTimer.Stop();if(!rendering)_=RenderAsync();};timerWired=true;}
            // Camera updates are throttled, not postponed until the drag ends.
            // An in-flight view still contains valid pixels and is positioned using its own native origin.
            if(replaceInput)renderTimer.Stop();if(!renderTimer.IsEnabled)renderTimer.Start();Macro.Invalidate();Micro.Invalidate();
        }
        private string DesignKey(ScreenPreset preset)
        {
            var key=Clone(preset);key.Id=new string('0',32);key.Name="Screen";key.Display=null;key.MicrostructurePng=null;key.Editor=null;
            return ScreenJson.Write(key)+"|"+context.Configuration.Adjustments.ProcessingBits+"|"+(UseQuadBox.IsChecked==true?quadRevision+1:0);
        }
        private async Task RenderAsync()
        {
            if(stopped||rendering||AngleInteractionActive||playbackPaused)return;rendering=true;pending=false;var cancel=new CancellationTokenSource();viewCancel=cancel;ViewResult completed=null;
            try
            {
                bool playback=playbackRequest!=null;double targetRotation=playbackRequestRotation;
                var preset=playbackRequest??Snapshot();playbackRequest=null;string key=DesignKey(preset);bool quad=UseQuadBox.IsChecked==true;
                int bits=context.Configuration.Adjustments.ProcessingBits==16?16:8,max=(1<<bits)-1,scene=sceneRevision;
                var texts=quadTexts.ToArray();var settings=Clone(context.Configuration);bool separate=separateQuad;
                if(quad&&texts.Length==0)throw new EditorException(L("LoadQuad"));
                double density=Math.Min(1,Mode.ScreenDensity),mm=regionMm,cx=centerX,cy=centerY,imageMm=Num(PhotoWidthBox.Text);
                if(mm<=0||imageMm<=0)throw new EditorException(L("PositiveSize"));
                double tone=ToneSlider.Value;
                int pattern=InputBox.SelectedIndex;var image=photoGray;int pw=photoWidth,ph=photoHeight;
                if(pattern==2&&image==null)throw new EditorException(L("LoadPhoto"));
                var demand=inks.Select(c=>c.FieldDemand).ToArray();var photoIntensities=inks.Select(c=>c.PhotoIntensity).ToArray();var visible=inks.Select(c=>c.Visible.IsChecked==true).ToArray();
                bool monochrome=MonochromeBox.IsChecked==true;var strengths=inks.Select(c=>c.Strength.Value).ToArray();
                int dropBits=Mode.ScreenBitDepth;
                double viewWidth=Math.Max(1,Macro.ActualWidth),viewHeight=Math.Max(1,Macro.ActualHeight),shortSide=Math.Min(viewWidth,viewHeight);
                int outWidth=Math.Max(1,(int)Math.Ceiling(viewWidth*Macro.Dpi/96.0)),outHeight=Math.Max(1,(int)Math.Ceiling(viewHeight*Macro.Dpi/96.0));
                double widthMm=mm*viewWidth/shortSide,heightMm=mm*viewHeight/shortSide;
                double nativeW=widthMm*preset.DpiX/25.4,nativeH=heightMm*preset.DpiY/25.4;
                double left=cx-nativeW/2,top=cy-nativeH/2;
                bool allowGpu=!playback&&!editorGpuFailed&&ScreenEditorGpuRenderer.Eligible(left,top,nativeW,nativeH,outWidth,outHeight,preset.Inks.Length,preset.Drops.Length);
                if(allowGpu&&editorGpu==null)
                {
                    try
                    {
                        var shader=await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///Assets/ScreenEditorTiles.bin"));
                        editorGpu=new ScreenEditorGpuRenderer((await FileIO.ReadBufferAsync(shader)).ToArray());
                    }
                    catch(Exception error){editorGpuFailed=true;allowGpu=false;ManagerLogger.WriteException("Loading editor GPU shader; using CPU",error);}
                }
                int cw=Math.Max(32,(int)Math.Ceiling(Micro.ActualWidth/microZoom)+8),ch=Math.Max(32,(int)Math.Ceiling(Micro.ActualHeight/microZoom*preset.DpiY/preset.DpiX)+8);
                int cl=(int)Math.Floor(cx-cw/2.0),ct=(int)Math.Floor(cy-ch/2.0);
                var prepToken=preparationCancel.Token;
                BusyRing.IsActive=true;StatusText.Foreground=new SolidColorBrush(ActualTheme==ElementTheme.Dark?Colors.WhiteSmoke:Colors.DimGray);
                StatusText.Text=preparedScreens.ContainsKey(key)?L("Updating"):L("Preparing");
                var result=await Task.Run(()=>
                {
                    var clock=Stopwatch.StartNew();bool built=false;PreparedScreen entry;
                    if(!preparedScreens.TryGetValue(key,out entry))
                    {
                        var tables=Tables(preset.Inks,bits,quad,texts,settings,separate,density);
                        var inspection=new ScreenInspection(preset.Algorithm,preset.Inks,tables,preset.Drops,dropBits,preset.DpiX,preset.DpiY,preset.Lpi,preset.Angle,CoreOptions(preset.Design));
                        var preparationWatch=Stopwatch.StartNew();
                        var sampler=inspection.Prepare(prepToken,message=>
                        {
                            if(prepToken.IsCancellationRequested)return;
                            string[] prefixes={"Lattice screen search: ","Adaptive round growth: ","Balancing screen phases: "};
                            string prefix=prefixes.FirstOrDefault(p=>message.StartsWith(p,StringComparison.Ordinal));
                            if(prefix==null)return;
                            string position=message.Substring(prefix.Length),elapsed=preparationWatch.Elapsed.ToString(@"mm\:ss");
                            _=Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low,()=>
                            {
                                if(!stopped&&!prepToken.IsCancellationRequested&&validDesignKey==null)
                                    StatusText.Text=L("Preparing")+" · "+position+" · "+elapsed;
                            });
                        },pyToneRIP.Services.ScreenEditorSimd.Accumulator);entry=new PreparedScreen {Inspection=inspection,Sampler=sampler};preparedScreens.Add(key,entry);built=true;
                        if(preparedScreens.Count>2){var oldest=preparedScreens.Where(k=>k.Key!=key).OrderBy(k=>k.Value.LastUsed).First();preparedScreens.Remove(oldest.Key);}
                    }
                    entry.LastUsed=Stopwatch.GetTimestamp();long prepMs=clock.ElapsedMilliseconds;cancel.Token.ThrowIfCancellationRequested();
                    if(entry.Scene!=scene)
                    {
                        double printWidth=imageMm*preset.DpiX/25.4,ratio=preset.DpiY/(double)preset.DpiX;
                        Func<int,int,int,ushort> source=(channel,x,y)=>
                        {
                            double gray=pattern==0?1-(quad?tone:demand[channel])/100.0:1-(x/printWidth+.5);
                            if(pattern==2)
                            {
                                double px=(pw-1)/2.0+x*pw/printWidth,py=(ph-1)/2.0+y*pw/(printWidth*ratio);
                                if(px<0||py<0||px>pw-1||py>ph-1)gray=1;
                                else {int ix=(int)px,iy=(int)py,jx=Math.Min(ix+1,pw-1),jy=Math.Min(iy+1,ph-1);double fx=px-ix,fy=py-iy;gray=((image[iy*pw+ix]*(1-fx)+image[iy*pw+jx]*fx)*(1-fy)+(image[jy*pw+ix]*(1-fx)+image[jy*pw+jx]*fx)*fy)/65535.0;}
                            }
                            return (ushort)Math.Floor(Math.Max(0,Math.Min(1,gray))*max+.5);
                        };
                        var viewSampler=pattern==2?entry.Sampler.WithChannelIntensity(photoIntensities):entry.Sampler;
                        // Photo, gradient and a QUAD field share the source tone.
                        // Independent channel fields retain their individual demands.
                        if(pattern!=0||quad)viewSampler=viewSampler.WithSharedInput();
                        entry.ViewSampler=viewSampler;entry.Source=source;
                        entry.NativeTiles=allowGpu?new ScreenEditorTileCache(viewSampler,source):null;
                        entry.Cache=new ScreenViewportCache(viewSampler,source,entry.NativeTiles==null?null:(Action<int,int,byte[][]>)entry.NativeTiles.Observe);entry.Scene=scene;
                    }
                    if(allowGpu&&entry.NativeTiles==null)
                    {
                        entry.NativeTiles=new ScreenEditorTileCache(entry.ViewSampler,entry.Source);
                        entry.Cache=new ScreenViewportCache(entry.ViewSampler,entry.Source,entry.NativeTiles.Observe);
                    }
                    if(entry.NativeTiles!=null){entry.NativeTiles.Enabled=allowGpu;if(allowGpu)entry.NativeTiles.CaptureView(left,top,nativeW,nativeH);}
                    var colors=preset.Inks.Select(i=>{var c=InkColor(i);return new[]{c.R,c.G,c.B};}).ToArray();
                    var palette=ScreenDisplayPalette.Create(preset.Drops,colors,visible,monochrome,strengths);
                    entry.Cache.SetPalette(palette);clock.Restart();
                    var codes=entry.Cache.ReadCodes(cl,ct,cw,ch,cancel.Token);
                    var micro=entry.Cache.Render(cl,ct,cw,ch,cw,ch,cancel.Token);
                    ScreenViewportFrame macro=null;List<ScreenEditorTileCache.Tile> gpuTiles=null;int newTiles=0,hits=0;
                    // A cold viewport stays on CPU. Its completed drop codes seed
                    // the editor cache without a second raster pass. Use the GPU
                    // only when most of the next viewport is already reusable.
                    int count=allowGpu?ScreenEditorTileCache.TileCount(left,top,nativeW,nativeH):0;
                    if(allowGpu&&entry.NativeTiles!=null&&entry.NativeTiles.Available(left,top,nativeW,nativeH)*2>=count)
                        gpuTiles=entry.NativeTiles.Read(left,top,nativeW,nativeH,cancel.Token,out newTiles,out hits);
                    else macro=entry.Cache.Render(left,top,nativeW,nativeH,outWidth,outHeight,cancel.Token);
                    return new ViewResult {Macro=macro,Micro=micro,Codes=codes,Palette=palette,GpuTiles=gpuTiles,NativeTiles=gpuTiles==null?null:entry.NativeTiles,CpuCache=gpuTiles==null?null:entry.Cache,NewTiles=macro?.NewTiles??newTiles,CachedTiles=macro?.CachedTiles??hits,PreparationMs=built?prepMs:0,RenderMs=clock.ElapsedMilliseconds,Angles=entry.Sampler.Angles,Frequencies=entry.Sampler.Frequencies};
                });
                completed=result;
                cancel.Token.ThrowIfCancellationRequested();if(stopped)return;
                if(result.GpuTiles!=null)
                {
                    var gpuClock=Stopwatch.StartNew();
                    try {result.GpuBitmap=editorGpu.Render(result.NativeTiles,result.GpuTiles,result.Palette,left,top,nativeW,nativeH,outWidth,outHeight);}
                    catch(Exception error)
                    {
                        editorGpuFailed=true;editorGpu?.Dispose();editorGpu=null;
                        result.NativeTiles.Enabled=false;
                        ManagerLogger.WriteException("Editor GPU rendering failed; using CPU",error);
                        result.Macro=await Task.Run(()=>result.CpuCache.Render(left,top,nativeW,nativeH,outWidth,outHeight,cancel.Token));
                        result.NewTiles=result.Macro.NewTiles;result.CachedTiles=result.Macro.CachedTiles;
                    }
                    result.RenderMs+=gpuClock.ElapsedMilliseconds;
                    cancel.Token.ThrowIfCancellationRequested();if(stopped)return;
                }
                Action present=()=>
                {
                    var device=CanvasDevice.GetSharedDevice();var nextMacro=result.GpuBitmap??CanvasBitmap.CreateFromBytes(device,result.Macro.Bgra,result.Macro.Width,result.Macro.Height,DirectXPixelFormat.B8G8R8A8UIntNormalized,96);result.GpuBitmap=null;
                    var nextMicro=CanvasBitmap.CreateFromBytes(device,result.Micro.Bgra,result.Micro.Width,result.Micro.Height,DirectXPixelFormat.B8G8R8A8UIntNormalized,96);
                    if(playback&&playing)CapturePreviousFrame();
                    macroBitmap?.Dispose();microBitmap?.Dispose();macroBitmap=nextMacro;microBitmap=nextMicro;
                    microCodes=result.Codes;codeLeft=cl;codeTop=ct;codeWidth=cw;codeHeight=ch;bitmapCenterX=cx;bitmapCenterY=cy;microBitmapCenterX=cl+cw/2.0;microBitmapCenterY=ct+ch/2.0;bitmapWidthMm=widthMm;bitmapHeightMm=heightMm;
                    frameDisplaySignature=ScreenJson.Write(preset.Display);
                    frameDrops=preset.Drops;framePalette=result.Palette;frameVisible=visible;rasterDx=preset.DpiX;rasterDy=preset.DpiY;validDesignKey=key;
                    ApplyButton.IsEnabled=SaveButton.IsEnabled=ExportButton.IsEnabled=true;
                    StatusText.Text=F("Statistics",result.PreparationMs,result.RenderMs,result.NewTiles,result.CachedTiles);
                    DetailsText.Text=string.Join("; ",preset.Inks.Select((ink,i)=>F("ChannelSummary",ink,result.Frequencies[i],result.Angles[i])))+Environment.NewLine+F("RasterSummary",widthMm,heightMm,preset.DpiX,preset.DpiY,bits);

                    if(playback&&playing){SetPlaybackRotation(targetRotation);BeginPlaybackTransition(result.PreparationMs+result.RenderMs);}
                    Macro.Invalidate();Micro.Invalidate();
                };
                if(playback)
                {
                    // A worker already running at Pause may finish, but its
                    // result belongs in the buffer, never on the paused view.
                    if(playing||playbackPaused)BufferPlaybackFrame(present);
                }
                else present();
            }
            catch(OperationCanceledException) { }
            catch(Exception error){StopPlayback();if(!stopped)ShowError(error);}
            finally {completed?.GpuBitmap?.Dispose();rendering=false;if(ReferenceEquals(viewCancel,cancel))viewCancel=null;cancel.Dispose();if(!stopped){BusyRing.IsActive=pending&&!playbackPaused;if(pending&&!playbackPaused){renderTimer.Stop();renderTimer.Start();}}}
        }
        private sealed class ViewResult
        {internal ScreenViewportFrame Macro,Micro;internal byte[][] Codes,Palette;internal long PreparationMs,RenderMs;internal double[] Angles,Frequencies;internal List<ScreenEditorTileCache.Tile> GpuTiles;internal ScreenEditorTileCache NativeTiles;internal ScreenViewportCache CpuCache;internal CanvasBitmap GpuBitmap;internal int NewTiles,CachedTiles;}
        private static ushort[][] Tables(string[] inks,int bits,bool quad,string[] texts,PyToneRipConfiguration config,bool separate,double density)
        {
            if(!quad){var raw=bits==16?QuadRuntime.CompileRaw16(0,0,1):QuadRuntime.CompileRaw8(0,0,1);return inks.Select(_=>raw).ToArray();}
            if(texts.Length==0)throw new InvalidDataException("Missing QUAD input.");var profiles=texts.Select(QuadProfile.Parse).ToArray();int[] first=Enumerable.Range(0,profiles.Length).Select(i=>i==0?100:0).ToArray();var p=config.Profiles;bool split=!separate&&p?.SplitTone==true;
            int[] blend=!separate?p?.Blend?.ToArray()??first:first;
            var runtime=new QuadRuntime(profiles,split?p.Highlights?.ToArray()??blend:blend,split?p.Midtones?.ToArray()??blend:blend,split?p.Shadows?.ToArray()??blend:blend,split,config.Adjustments.Gamma,config.Adjustments.InkLimit,density);
            return inks.Select(i=>bits==16?runtime.Compile16(i):runtime.Compile8(i)).ToArray();
        }
        private void DrawMacro(CanvasControl sender,CanvasDrawEventArgs args)
        {
            if(DrawPlayback(args.DrawingSession,sender.ActualWidth,sender.ActualHeight,true))return;
            DrawMacroFrame(args.DrawingSession,sender.ActualWidth,sender.ActualHeight);
        }
        private void DrawMacroFrame(CanvasDrawingSession d,double viewWidth,double viewHeight)
        {
            d.Clear(Colors.White);if(macroBitmap==null)return;
            double side=Math.Min(viewWidth,viewHeight),scale=side/regionMm,drawWidth=bitmapWidthMm*scale,drawHeight=bitmapHeightMm*scale;
            double x=(viewWidth-drawWidth)/2-(centerX-bitmapCenterX)*25.4/rasterDx*scale,y=(viewHeight-drawHeight)/2-(centerY-bitmapCenterY)*25.4/rasterDy*scale;
            d.DrawImage(macroBitmap,new Rect(x,y,drawWidth,drawHeight),macroBitmap.Bounds,1,CanvasImageInterpolation.Linear);
            if(microBitmap==null||Micro.ActualWidth<=0||Micro.ActualHeight<=0)return;
            // Both views share a native-raster centre. Project the visible
            // micro viewport, not its larger cached tile buffer, into mm/DIPs.
            double nativeWidth=Micro.ActualWidth/microZoom;
            double nativeHeight=Micro.ActualHeight/(microZoom*rasterDx/rasterDy);
            double regionWidth=nativeWidth*25.4/rasterDx*scale;
            double regionHeight=nativeHeight*25.4/rasterDy*scale;
            // The outline marks the intersection with the macro view when the
            // micro viewport extends past it. Keep edge strokes visible.
            double left=Math.Max(1,(viewWidth-regionWidth)/2);
            double top=Math.Max(1,(viewHeight-regionHeight)/2);
            double right=Math.Min(viewWidth-1,(viewWidth+regionWidth)/2);
            double bottom=Math.Min(viewHeight-1,(viewHeight+regionHeight)/2);
            if(right>left&&bottom>top)
            {
                var visibleRegion=new Rect(left,top,right-left,bottom-top);
                d.DrawRectangle(visibleRegion,Colors.Black,3);
                d.DrawRectangle(visibleRegion,Colors.LimeGreen,1.5f);
            }
        }
        private void DrawMicro(CanvasControl sender,CanvasDrawEventArgs args)
        {
            if(DrawPlayback(args.DrawingSession,sender.ActualWidth,sender.ActualHeight,false))return;
            DrawMicroStructure(args.DrawingSession,sender.ActualWidth,sender.ActualHeight,centerX,centerY,microZoom,PointViewBox.SelectedIndex==1);
        }
        private void DrawMicroStructure(CanvasDrawingSession d,double viewWidth,double viewHeight,double viewX,double viewY,double zoom,bool exact)
        {
            d.Clear(Colors.White);if(microBitmap==null)return;
            double sy=zoom*rasterDx/rasterDy;
            if(exact||zoom<3)
            {
                double x=viewWidth/2+(microBitmapCenterX-viewX-codeWidth/2.0)*zoom,y=viewHeight/2+(microBitmapCenterY-viewY-codeHeight/2.0)*sy;
                d.DrawImage(microBitmap,new Rect(x,y,codeWidth*zoom,codeHeight*sy),microBitmap.Bounds,1,exact?CanvasImageInterpolation.NearestNeighbor:CanvasImageInterpolation.Linear);return;
            }
            for(int y=0;y<codeHeight;y++)
            {
                float py=(float)(viewHeight/2+(codeTop+y+.5-viewY)*sy);if(py< -sy||py>viewHeight+sy)continue;
                for(int x=0;x<codeWidth;x++)
                {
                    float px=(float)(viewWidth/2+(codeLeft+x+.5-viewX)*zoom);if(px< -zoom||px>viewWidth+zoom)continue;
                    double r=255,g=255,b=255,largest=0;
                    for(int c=0;c<microCodes.Length;c++)
                    {
                        if(!frameVisible[c])continue;int code=microCodes[c][y*codeWidth+x];if(code==0)continue;double amount=frameDrops[code-1];largest=Math.Max(largest,amount);int index=code*3;
                        r*=framePalette[c][index]/255.0;g*=framePalette[c][index+1]/255.0;b*=framePalette[c][index+2]/255.0;
                    }
                    if(largest>0){double radius=.5*Math.Sqrt(largest);d.FillEllipse(px,py,(float)(radius*zoom),(float)(radius*sy),Color.FromArgb(255,(byte)Math.Round(r),(byte)Math.Round(g),(byte)Math.Round(b)));}
                }
            }
        }
        private void MicroWheel(object sender,PointerRoutedEventArgs e)
        {
            StopPlayback();microZoom=Math.Max(.5,Math.Min(128,microZoom*Math.Pow(1.2,e.GetCurrentPoint(Micro).Properties.MouseWheelDelta/120.0)));Micro.Invalidate();Macro.Invalidate();
            // Increasing zoom only magnifies cached points. Fetch more native pixels only when zooming out beyond the cached rectangle.
            if(Micro.ActualWidth/microZoom>codeWidth-6||Micro.ActualHeight/microZoom*rasterDy/rasterDx>codeHeight-6)ScheduleView();e.Handled=true;
        }
        private void MacroWheel(object sender,PointerRoutedEventArgs e)
        {
            regionMm=Math.Max(.05,regionMm*Math.Pow(.8,e.GetCurrentPoint(Macro).Properties.MouseWheelDelta/120.0));RegionBox.Text=N(regionMm);ScheduleView();e.Handled=true;
        }
        private void ViewPressed(object sender,PointerRoutedEventArgs e)
        {
            var control=(CanvasControl)sender;draggingView=true;dragStart=e.GetCurrentPoint(control).Position;dragX=centerX;dragY=centerY;control.CapturePointer(e.Pointer);e.Handled=true;
        }
        private void ViewMoved(object sender,PointerRoutedEventArgs e)
        {
            if(!draggingView)return;var control=(CanvasControl)sender;var point=e.GetCurrentPoint(control).Position;
            double pixelsPerNative=control==Micro?microZoom:Math.Min(Macro.ActualWidth,Macro.ActualHeight)/(regionMm*rasterDx/25.4);
            centerX=dragX-(point.X-dragStart.X)/pixelsPerNative;centerY=dragY-(point.Y-dragStart.Y)/pixelsPerNative*rasterDy/rasterDx;ScheduleView();e.Handled=true;
        }
        private void ViewReleased(object sender,PointerRoutedEventArgs e){draggingView=false;((CanvasControl)sender).ReleasePointerCapture(e.Pointer);}
        private void ViewSizeChanged(object sender,SizeChangedEventArgs e){if(!loading&&IsLoaded)ScheduleView();}
        private async void LoadQuad(object sender,RoutedEventArgs e)
        {
            try
            {
                var picker=new FileOpenPicker();picker.FileTypeFilter.Add(".quad");var file=await picker.PickSingleFileAsync();if(file==null)return;
                string text=await FileIO.ReadTextAsync(file);var profile=QuadProfile.Parse(text);if(inks.Any(c=>!profile.InkNames.Contains(c.Ink)))throw new EditorException(L("InvalidPreset"));
                previewQuadPath=ExternalCurveAccessStore.Register(file);quadTexts=new List<string>{text};separateQuad=true;quadRevision++;loading=true;UseQuadBox.IsChecked=true;loading=false;ScheduleDesign();
            }
            catch(Exception error){ShowError(error);}
        }
        private async void LoadPhoto(object sender,RoutedEventArgs e)
        {
            try
            {
                var picker=new FileOpenPicker();foreach(string ext in new[]{".tif",".tiff",".png",".jpg",".jpeg"})picker.FileTypeFilter.Add(ext);var file=await picker.PickSingleFileAsync();if(file==null)return;
                await LoadPhotoFileAsync(file);
                previewPhotoToken=Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Add(file);
                loading=true;InputBox.SelectedIndex=2;loading=false;ScheduleInput();
            }
            catch(Exception error){ShowError(error);}
        }
        private async Task LoadPhotoFileAsync(StorageFile file)
        {
                StatusText.Text=L("LoadingPhoto");
                using(var stream=await file.OpenReadAsync())
                {
                    var decoder=await BitmapDecoder.CreateAsync(stream);bool sixteen=context.Configuration.Adjustments.ProcessingBits==16;
                    bool gray=decoder.BitmapPixelFormat==BitmapPixelFormat.Gray16||decoder.BitmapPixelFormat==BitmapPixelFormat.Gray8;
                    var format=gray?decoder.BitmapPixelFormat:sixteen?BitmapPixelFormat.Rgba16:BitmapPixelFormat.Rgba8;
                    int sourceBits=format==BitmapPixelFormat.Gray16||format==BitmapPixelFormat.Rgba16?16:8,channels=gray?1:4;
                    var provider=await decoder.GetPixelDataAsync(format,gray?BitmapAlphaMode.Ignore:BitmapAlphaMode.Straight,new BitmapTransform(),ExifOrientationMode.RespectExifOrientation,ColorManagementMode.DoNotColorManage);
                    var bytes=provider.DetachPixelData();int width=(int)decoder.OrientedPixelWidth,height=(int)decoder.OrientedPixelHeight,bits=sixteen?16:8;
                    var data=await Task.Run(()=>
                    {
                        var result=new ushort[checked(width*height)];var samples=new ushort[width*channels];var row=new ushort[width];
                        for(int y=0;y<height;y++){int start=y*width*channels;for(int i=0;i<samples.Length;i++)samples[i]=sourceBits==16?(ushort)(bytes[(start+i)*2]|bytes[(start+i)*2+1]<<8):bytes[start+i];GrayConversion.Convert(samples,width,sourceBits,bits,gray?SampleColorSpace.Gray:SampleColorSpace.Rgb,!gray,false,row,CancellationToken.None);for(int x=0;x<width;x++)result[y*width+x]=(ushort)(row[x]*(sixteen?1:257));}return result;
                    });
                    photoGray=data;photoWidth=width;photoHeight=height;centerX=centerY=0;
                }
                var thumb=new BitmapImage {DecodePixelWidth=160};using(var stream=await file.OpenReadAsync())await thumb.SetSourceAsync(stream);PhotoImage.Source=thumb;
        }
        private void Stop()
        {
            if(stopped)return;stopped=true;StopPlayback();renderTimer.Stop();preparationCancel.Cancel();viewCancel?.Cancel();editorGpu?.Dispose();editorGpu=null;macroBitmap?.Dispose();microBitmap?.Dispose();Micro.RemoveFromVisualTree();Macro.RemoveFromVisualTree();Wheel.RemoveFromVisualTree();
        }
    }
}
