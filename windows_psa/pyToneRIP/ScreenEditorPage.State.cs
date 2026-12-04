using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;
using pyToneRIP.Models;
using pyToneRIP.Services;
using pyToneRIP.Shared;

namespace pyToneRIP
{
    public sealed partial class ScreenEditorPage
    {
        private bool anglePointerInteraction,angleKeyInteraction,angleViewPending;
        private bool AngleInteractionActive=>anglePointerInteraction||angleKeyInteraction;
        private void BeginAngleInteraction(bool keyboard=false)
        {
            bool wasActive=AngleInteractionActive;
            if(keyboard)angleKeyInteraction=true;else anglePointerInteraction=true;
            if(wasActive)return;
            angleViewPending=rendering||pending;StopPlayback();renderTimer.Stop();pending=false;
            preparationCancel.Cancel();preparationCancel.Dispose();preparationCancel=new System.Threading.CancellationTokenSource();viewCancel?.Cancel();BusyRing.IsActive=false;
            ApplyButton.IsEnabled=SaveButton.IsEnabled=ExportButton.IsEnabled=false;
        }
        private void EndAngleInteraction(bool keyboard=false)
        {
            bool wasActive=AngleInteractionActive;
            if(keyboard)angleKeyInteraction=false;else anglePointerInteraction=false;
            if(wasActive&&!AngleInteractionActive&&!stopped)
            {
                bool refresh=angleViewPending;angleViewPending=false;ScheduleDesign();
                if(refresh&&validDesignKey!=null)ScheduleView(true);
            }
        }
        private void HookAngleInteraction(Windows.UI.Xaml.Controls.Slider slider)
        {
            slider.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((s,e)=>BeginAngleInteraction()),true);
            slider.AddHandler(UIElement.PointerReleasedEvent,new PointerEventHandler((s,e)=>EndAngleInteraction()),true);
            slider.AddHandler(UIElement.PointerCanceledEvent,new PointerEventHandler((s,e)=>EndAngleInteraction()),true);
            slider.AddHandler(UIElement.PointerCaptureLostEvent,new PointerEventHandler((s,e)=>EndAngleInteraction()),true);
            slider.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler((s,e)=>
            {
                if(IsAngleKey(e.Key))BeginAngleInteraction(true);
            }),true);
            slider.AddHandler(UIElement.KeyUpEvent,new KeyEventHandler((s,e)=>
            {
                if(IsAngleKey(e.Key))EndAngleInteraction(true);
            }),true);
            slider.LostFocus+=(s,e)=>{if(angleKeyInteraction)EndAngleInteraction(true);};
        }
        private static bool IsAngleKey(Windows.System.VirtualKey key)=>
            key==Windows.System.VirtualKey.Left||key==Windows.System.VirtualKey.Right
            ||key==Windows.System.VirtualKey.Up||key==Windows.System.VirtualKey.Down
            ||key==Windows.System.VirtualKey.PageUp||key==Windows.System.VirtualKey.PageDown
            ||key==Windows.System.VirtualKey.Home||key==Windows.System.VirtualKey.End;
        private static bool IsNumericEditorText(string text,bool integer,bool signed)
        {
            bool separator=false;
            for(int i=0;i<text.Length;i++)
            {
                char c=text[i];if(c>='0'&&c<='9')continue;
                if(signed&&i==0&&c=='-')continue;
                if(!integer&&!separator&&(c=='.'||c==',')){separator=true;continue;}
                return false;
            }
            return true;
        }
        private void FilterNumericInput(Windows.UI.Xaml.Controls.TextBox box,bool integer=false,bool signed=false)
        {
            var scope=new InputScope();scope.Names.Add(new InputScopeName(InputScopeNameValue.Number));box.InputScope=scope;
            box.BeforeTextChanging+=(sender,e)=>{if(!loading&&!IsNumericEditorText(e.NewText,integer,signed))e.Cancel=true;};
        }
        private double MaximumLpi(bool channel=false)
        {
            var dpi=Mode?.RasterResolutionDpi??Mode?.ResolutionDpi;
            double divisor=!channel&&SelectedAlgorithm=="Lattice-Based Screen Set / 2016"?2:4;
            return dpi==null?600:Math.Min(600,Math.Min(dpi[0],dpi[1])/divisor);
        }
        private Windows.UI.Xaml.Controls.Grid BuildPhaseInput(Windows.UI.Xaml.Controls.TextBox box)=>
            BuildNumberInput(box,0,()=>1,.01,.001,false,false);
        private Windows.UI.Xaml.Controls.Grid BuildLpiInput(Windows.UI.Xaml.Controls.TextBox box,bool automatic,bool minimum=false,Windows.UI.Xaml.Controls.Grid host=null)=>
            BuildNumberInput(box,minimum?0:10,()=>minimum?600:MaximumLpi(automatic),1,.1,automatic,true,host);
        private Windows.UI.Xaml.Controls.Grid BuildNumberInput(Windows.UI.Xaml.Controls.TextBox box,double minimum,Func<double> maximum,
            double step,double fineStep,bool automatic,bool angles,Windows.UI.Xaml.Controls.Grid host=null)
        {
            FilterNumericInput(box);
            var grid=host??new Windows.UI.Xaml.Controls.Grid();
            if(host==null)grid.Children.Add(box);box.Padding=new Thickness(8,8,26,8);
            Action commit=()=>
            {
                if(loading)return;
                if(!(automatic&&string.IsNullOrWhiteSpace(box.Text)))box.Text=N(BoundedNumber(box.Text,minimum,maximum()));
                if(angles)UpdateAngles();ScheduleDesign();
            };
            Action<double> change=direction=>
            {
                if(loading||!box.IsEnabled)return;
                bool fine=(Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift)&Windows.UI.Core.CoreVirtualKeyStates.Down)!=0;
                string text=automatic&&string.IsNullOrWhiteSpace(box.Text)?LpiBox.Text:box.Text;
                box.Text=N(StepNumber(text,minimum,maximum(),direction*(fine?fineStep:step)));
                if(angles)UpdateAngles();ScheduleDesign();
            };
            var arrows=new Windows.UI.Xaml.Controls.StackPanel {HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,2,2)};
            foreach(int direction in new[]{1,-1})
            {
                var button=new Windows.UI.Xaml.Controls.Primitives.RepeatButton {Width=22,Height=15,MinWidth=0,MinHeight=0,Padding=new Thickness(0),IsTabStop=false,
                    Content=new Windows.UI.Xaml.Controls.FontIcon {Glyph=direction>0?"\uE70E":"\uE70D",FontSize=8}};
                button.SetBinding(IsEnabledProperty,new Windows.UI.Xaml.Data.Binding {Source=box,Path=new PropertyPath("IsEnabled")});
                button.Click+=(sender,e)=>change(direction);arrows.Children.Add(button);
            }
            grid.Children.Add(arrows);
            Action hint=()=>Windows.UI.Xaml.Controls.ToolTipService.SetToolTip(grid,N(minimum)+"–"+N(maximum())+" · "+N(step)+" · ⇧: "+N(fineStep));
            hint();grid.PointerEntered+=(sender,e)=>hint();
            box.BeforeTextChanging+=(sender,e)=>
            {
                if(loading)return;double value;string text=e.NewText.Replace(',','.');
                // A prefix below the minimum must remain typeable (e.g. 1 -> 15 -> 150).
                // Commit and stepping always enforce both ends of the range.
                e.Cancel=e.Cancel||text.Length>0&&text!="."&&(!double.TryParse(text,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out value)||value<0||value>maximum());
            };
            box.LostFocus+=(sender,e)=>commit();
            box.KeyDown+=(sender,e)=>
            {
                if(e.Key==Windows.System.VirtualKey.Up||e.Key==Windows.System.VirtualKey.Down)
                {change(e.Key==Windows.System.VirtualKey.Up?1:-1);e.Handled=true;}
                else if(e.Key==Windows.System.VirtualKey.Enter){commit();e.Handled=true;}
            };
            box.PointerWheelChanged+=(sender,e)=>
            {
                if(!box.IsEnabled)return;change(e.GetCurrentPoint(box).Properties.MouseWheelDelta/120.0);e.Handled=true;
            };
            return grid;
        }
        private static double BoundedNumber(string text,double minimum,double maximum)
        {
            double value;
            return double.TryParse(text.Replace(',','.'),System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out value)
                ?Math.Max(minimum,Math.Min(maximum,value)):minimum;
        }
        private static double StepNumber(string text,double minimum,double maximum,double step)=>
            Math.Max(minimum,Math.Min(maximum,Math.Round(BoundedNumber(text,minimum,maximum)+step,3)));
        private static bool HitWheelArrow(double x,double y,double length,double angle)
        {
            double radians=angle*Math.PI/180,co=Math.Cos(radians),si=Math.Sin(radians);
            double along=x*co-y*si,across=x*si+y*co;
            // Include the visible shaft and tip, but exclude the ambiguous centre.
            double nearest=Math.Max(14,Math.Min(length,along));
            return (along-nearest)*(along-nearest)+across*across<=12*12;
        }
        private string previewQuadPath,previewPhotoToken;
        private ScreenEditorInput CaptureEditorInput()=>new ScreenEditorInput
        {
            Input=new[]{"field","gradient","photo"}[Math.Max(0,InputBox.SelectedIndex)],Tone=ToneSlider.Value,
            Demands=inks.ToDictionary(c=>c.Ink,c=>c.FieldDemand),PhotoIntensities=inks.ToDictionary(c=>c.Ink,c=>c.PhotoIntensity),VisibleInks=inks.Where(c=>c.Visible.IsChecked==true).Select(c=>c.Ink).ToList(),
            RegionMm=regionMm,PhotoWidthMm=Num(PhotoWidthBox.Text),Zoom=microZoom,PointView=PointViewBox.SelectedIndex==1?"pixels":"drops",
            CenterX=centerX,CenterY=centerY,UseQuad=UseQuadBox.IsChecked==true,QuadPath=separateQuad?previewQuadPath:null,PhotoToken=previewPhotoToken,
            Rotation=rotation,ChannelAngles=inks.ToDictionary(c=>c.Ink,c=>c.Angle)
        };
        private async Task RestoreEditorInputAsync(ScreenEditorInput input)
        {
            input=input??new ScreenEditorInput();input.Validate();bool previous=loading;loading=true;IsEnabled=false;
            try
            {
                ToneSlider.Value=input.Tone;ToneText.Text=F("Tone",N(input.Tone));
                foreach(var row in inks)
                {
                    double demand;row.FieldDemand=input.Demands!=null&&input.Demands.TryGetValue(row.Ink,out demand)?demand:input.Tone;
                    double intensity;row.PhotoIntensity=input.PhotoIntensities!=null&&input.PhotoIntensities.TryGetValue(row.Ink,out intensity)?intensity:100;
                    row.Visible.IsChecked=input.VisibleInks==null||input.VisibleInks.Contains(row.Ink);
                }
                regionMm=input.RegionMm;RegionBox.Text=N(regionMm);PhotoWidthBox.Text=N(input.PhotoWidthMm);microZoom=input.Zoom;
                PointViewBox.SelectedIndex=input.PointView=="pixels"?1:0;InputBox.SelectedIndex=Array.IndexOf(new[]{"field","gradient","photo"},input.Input);
                if(input.Rotation.HasValue&&Math.Abs(Quarter(input.Rotation.Value)-Quarter(rotation))<1e-8)
                {
                    double delta=Delta(input.Rotation.Value-rotation);rotation=input.Rotation.Value;RotationSlider.Value=rotation;
                    foreach(var row in inks)
                    {
                        double angle;row.Angle=Turn(row.Angle+delta);
                        if(input.ChannelAngles!=null&&input.ChannelAngles.TryGetValue(row.Ink,out angle)&&Math.Abs(Quarter(angle)-Quarter(row.Angle))<1e-8)row.Angle=angle;
                        row.AngleSlider.Value=Turn(row.Angle);row.AngleText.Text=row.Ink+" · "+N(Turn(row.Angle))+"°";
                    }
                }
                RotationText.Text=F("Rotation",N(rotation));RotationValueBox.Text=N(rotation);Wheel.Invalidate();
                if(input.UseQuad)
                {
                    quadTexts=new List<string>();previewQuadPath=input.QuadPath;separateQuad=!string.IsNullOrWhiteSpace(input.QuadPath);
                    var paths=separateQuad?new[]{input.QuadPath}:(context.Configuration.Profiles?.Curves??new List<string>()).ToArray();
                    foreach(string path in paths)
                    {
                        try {quadTexts.Add(await FileIO.ReadTextAsync(await ExternalCurveAccessStore.OpenCurrentAsync(path)));}
                        catch(Exception error){ManagerLogger.WriteException("Restoring editor QUAD",error);}
                    }
                }
                UseQuadBox.IsChecked=input.UseQuad;quadRevision++;
                if(input.Input=="photo"&&(!string.Equals(input.PhotoToken,previewPhotoToken,StringComparison.Ordinal)||photoGray==null))
                {
                    photoGray=null;PhotoImage.Source=null;previewPhotoToken=input.PhotoToken;
                    if(!string.IsNullOrEmpty(input.PhotoToken)&&StorageApplicationPermissions.FutureAccessList.ContainsItem(input.PhotoToken))
                        await LoadPhotoFileAsync(await StorageApplicationPermissions.FutureAccessList.GetFileAsync(input.PhotoToken));
                }
                centerX=input.CenterX;centerY=input.CenterY;sceneRevision++;UpdateDemandControls();
            }
            finally {loading=previous;if(!stopped)IsEnabled=true;}
        }
        private async Task EnsureThumbnailFrameAsync()
        {
            // Reuse prepared screens. Finish only the pending view/input update before capturing it.
            renderTimer.Stop();
            while(rendering&&!stopped){await Task.Delay(20);renderTimer.Stop();}
            if(stopped)throw new OperationCanceledException();
            if(pending)await RenderAsync();
        }
        private void RotationValueCommitted(object sender,RoutedEventArgs e)
        {
            if(loading)return;
            try
            {
                double value=Num(RotationValueBox.Text.Trim().TrimEnd('°').Replace(',','.'));
                if(value<0||value>360)throw new EditorException(F("InvalidValue",RotationValueBox.Text));
                RotationSlider.Value=value;RotationValueBox.Text=N(rotation);
            }
            catch(Exception error){ShowError(error);}
        }
        private void RotationValueKeyDown(object sender,KeyRoutedEventArgs e)
        {if(e.Key==Windows.System.VirtualKey.Enter){RotationValueCommitted(sender,e);e.Handled=true;}}
        private void RotationPrecisionKey(object sender,KeyRoutedEventArgs e)
        {
            bool fine=(Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift)&Windows.UI.Core.CoreVirtualKeyStates.Down)!=0;
            RotationSlider.SmallChange=fine?.01:.1;
        }
        private void RotationWheel(object sender,PointerRoutedEventArgs e)
        {
            bool fine=(Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift)&Windows.UI.Core.CoreVirtualKeyStates.Down)!=0;
            double step=fine?.01:.1;
            RotationSlider.Value=Math.Max(0,Math.Min(360,Math.Round(rotation+e.GetCurrentPoint(RotationSlider).Properties.MouseWheelDelta/120.0*step,2)));
            e.Handled=true;
        }
    }
}
