using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using pyToneRIP.Models;
using pyToneRIP.Services;
using pyToneRIP.Shared;
using pyToneRIP.RipCore;
using System.Numerics;

namespace pyToneRIP
{
    public sealed partial class ScreenEditorPage : Page
    {
        private readonly ScreenEditorContext context;
        private readonly PrinterCapability printer;
        private readonly TaskCompletionSource<string> completion=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<string> Completion=>completion.Task;
        private bool loading=true,finished;
        private string presetId=Guid.NewGuid().ToString("N");
        private ScreeningSelection design=new ScreeningSelection();
        private readonly Dictionary<string,FrameworkElement> fields=new Dictionary<string,FrameworkElement>();
        private readonly List<InkControl> inks=new List<InkControl>();
        private double rotation=45;
        private int wheelDrag=-2;
        private double lastWheelAngle;
        private bool draggingView;
        private Point dragStart;
        private double dragX,dragY;
        private sealed class InkControl
        {
            internal string Ink;
            internal double Angle,FieldDemand,PhotoIntensity=100;
            internal bool Manual;
            internal Slider AngleSlider,Demand;
            internal TextBox Lpi,U,V;
            internal CheckBox Visible,Primary;
            internal TextBlock AngleText,StrengthText,DemandText;
            internal Slider Strength;
            internal StackPanel StrengthPanel;
        }
        private static string L(string key)=>LocalizationService.Get("ScreenEditor."+key);
        private static string F(string key,params object[] args)=>LocalizationService.Format("ScreenEditor."+key,args);
        private sealed class EditorException : ScreenEditorUiException {internal EditorException(string message):base(message){}}
        private sealed class EditorChoice
        {
            internal string Id;
            internal string Label;
            public override string ToString()=>Label;
        }
        private string SelectedAlgorithm=>(AlgorithmBox.SelectedItem as EditorChoice)?.Id;
        private void SelectAlgorithm(string id)=>AlgorithmBox.SelectedItem=((IEnumerable<EditorChoice>)AlgorithmBox.ItemsSource).First(c=>c.Id==id);
        private static string FieldLabel(string id)=>L("Advanced."+(id.StartsWith("LatticeBasis",StringComparison.Ordinal)&&id.Length==14?"BasisMatrix":id))+(id.StartsWith("LatticeBasis",StringComparison.Ordinal)&&id.Length==14?" ["+id[12]+", "+id[13]+"]":"");
        private static string N(double value)=>value.ToString("0.###",CultureInfo.CurrentCulture);
        private static double Num(string text)
        {
            double value;if(!(double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out value)||double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value))||double.IsNaN(value)||double.IsInfinity(value))throw new EditorException(F("InvalidValue",text));return value;
        }
        private static double Turn(double value)=>(value%360+360)%360;
        private static double Quarter(double value)=>(value%90+90)%90;
        private static double Delta(double value)=>(value+540)%360-180;
        private static Color InkColor(string ink)
        {
            switch(ink.ToUpperInvariant())
            {
                case "C":return Color.FromArgb(255,0,165,215);case "LC":return Colors.LightSkyBlue;
                case "M":case "VM":return Color.FromArgb(255,215,30,145);case "LM":case "VLM":return Colors.Orchid;
                case "Y":return Colors.Gold;case "K":case "PK":case "MK":return Colors.Black;
                case "LK":return Colors.DimGray;case "LLK":return Colors.Silver;case "R":return Colors.Red;case "G":return Colors.Green;case "B":return Colors.Blue;
                default:return Colors.SlateGray;
            }
        }
        internal ScreenEditorPage(ScreenEditorContext context,PrinterCapability printer)
        {
            this.context=context;this.printer=printer;InitializeComponent();InitializeText();UpdatePlaybackButton();HookAngleInteraction(RotationSlider);
            AlgorithmBox.ItemsSource=ScreenPreset.Algorithms.Select(id=>new EditorChoice {Id=id,Label=ScreenEditorStrings.Algorithm(id)}).ToArray();ModeBox.ItemsSource=ScreenPresetStore.EditorModes(printer,context.Configuration.Printer.Mode);
            var config=context.Configuration;ModeBox.SelectedItem=printer.Modes.First(m=>m.Id==config.Printer.Mode);
            SelectAlgorithm(ScreenPreset.Algorithms.Contains(config.Adjustments.Dither)?config.Adjustments.Dither:ScreenPreset.Algorithms[0]);
            LpiBox.Text=N(config.Adjustments.RosetteLpi);rotation=config.Adjustments.RosetteAngle;RotationSlider.Value=rotation;
            presetId=string.IsNullOrWhiteSpace(config.Adjustments.ScreenPresetId)?presetId:config.Adjustments.ScreenPresetId;
            design=Clone(config.Adjustments.RosetteDesign??new ScreeningSelection());BuildAdvanced();BuildInks();
            InputBox.ItemsSource=new[]{L("Field"),L("Gradient"),L("Photo")};InputBox.SelectedIndex=0;
            PointViewBox.ItemsSource=new[]{L("SmoothDrops"),L("ExactPixels")};PointViewBox.SelectedIndex=0;
            BuildLpiInput(LpiBox,false,host:LpiInputHost);
            FilterNumericInput(RotationValueBox);FilterNumericInput(RegionBox);FilterNumericInput(PhotoWidthBox);
            UpdateAlgorithm();UpdateAngles();loading=false;
            Loaded+=async(s,e)=>await InitializeAsync();Unloaded+=(s,e)=>Stop();
            ApplicationView.GetForCurrentView().Consolidated+=(s,e)=>Finish(null);
        }
        private static TValue Clone<TValue>(TValue value)=>ScreenJson.Read<TValue>(ScreenJson.Write(value));
        private void InitializeText()
        {
            TitleText.Text=L("Title");PrinterText.Text=context.QueueName;
            OpenButton.Label=L("OpenJson");SaveButton.Label=L("SavePreset");CopyButton.Label=L("Duplicate");ExportButton.Label=L("ExportJson");
            NameBox.Header=L("PresetName");NameBox.Text=L("NewScreen");ModeBox.Header=L("PrintMode");AlgorithmBox.Header=L("AlgorithmLabel");
            PresetLabel.Text=L("SavedPresets");RotationText.Text=F("Rotation",45);
            InputBox.Header=L("InputSource");RegionBox.Header=L("Region");PhotoWidthBox.Header=L("PhotoWidth");PointViewBox.Header=L("DotView");
            MicroTitle.Text=L("Micro");MacroTitle.Text=L("Macro");
            QuadButton.Content=L("LoadQuad");PhotoButton.Content=L("LoadPhoto");AdvancedButton.Content=L("AdvancedButton");
            CloseButton.Content=L("Close");ApplyButtonText.Text=L("Apply");
            ToolTipService.SetToolTip(ApplyButton,L("ApplyHelp"));
            WheelHelp.Text=L("WheelHelp");
            ViewHelp.Text=L("ViewHelp");
            MonochromeBox.Content=L("Monochrome");
            ToolTipService.SetToolTip(MonochromeBox,L("MonoHelp"));
            ToolTipService.SetToolTip(RotationSlider,"← →: "+N(.1)+"° · ⇧: "+N(.01)+"°");
            ToolTipService.SetToolTip(RotationValueBox,WheelHelp.Text);
            ToolTipService.SetToolTip(Wheel,WheelHelp.Text);ToolTipService.SetToolTip(PointViewBox,ViewHelp.Text);
        }
        private async Task InitializeAsync()
        {
            try
            {
                await LoadSavedAsync();var current=(SavedBox.ItemsSource as List<ScreenPreset>)?.FirstOrDefault(p=>p.Id==presetId);if(current!=null){NameBox.Text=current.Name;SetDisplay(current.Display);}
                quadTexts=new List<string>();
                foreach(string path in context.Configuration.Profiles?.Curves??new List<string>())
                {
                    try {quadTexts.Add(await FileIO.ReadTextAsync(await ExternalCurveAccessStore.OpenCurrentAsync(path)));}
                    catch(Exception error){ManagerLogger.WriteException("Editor QUAD access",error);}
                }
                await RestoreEditorInputAsync(current?.Editor);
                ScheduleDesign();
            }
            catch(Exception error){ShowError(error);}
        }
        private static void AddLabel(Panel panel,string label,FrameworkElement control)
        {panel.Children.Add(new TextBlock {Text=label,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,3)});panel.Children.Add(control);}
        private void BuildAdvanced()
        {
            var choices=new Dictionary<string,string[]> {
                {"AngleSet",new[]{"legacy","set_1","set_2","custom"}},{"Center",new[]{"auto","dot_centered","clear_centered"}},{"DotShape",new[]{"auto","euclidean_round","simple_round"}},
                {"DropMode",new[]{"variable","fixed_max"}},{"LatticeSet",new[]{"design","octagon_6","square_7","diamond_6"}},{"LatticeBasis",new[]{"square","rectangular","parallelogram","custom_basis"}}};
            foreach(var p in typeof(ScreeningSelection).GetProperties().Where(p=>p.Name!="Channels"))
            {
                Control control;object value=p.GetValue(design);
                if(choices.ContainsKey(p.Name))
                {
                    var options=choices[p.Name].Select(id=>new EditorChoice {Id=id,Label=L("Advanced."+id)}).ToArray();
                    var box=new ComboBox {ItemsSource=options,SelectedItem=options.First(c=>c.Id==(string)value),HorizontalAlignment=HorizontalAlignment.Stretch};
                    box.SelectionChanged+=(s,e)=>{if(!loading){if(p.Name=="AngleSet")ResetSetAngles();ScheduleDesign();}};control=box;
                }
                else if(p.PropertyType==typeof(bool)){var check=new CheckBox {IsChecked=(bool)value};check.Checked+=InputCheckedDesign;check.Unchecked+=InputCheckedDesign;control=check;}
                else
                {
                    var box=new TextBox {Text=p.PropertyType==typeof(double)?((double)value).ToString("0.##############################",CultureInfo.CurrentCulture):Convert.ToString(value,CultureInfo.InvariantCulture)};
                    if(p.Name!="LatticeMinimumLpi")
                    {
                        FilterNumericInput(box,p.PropertyType==typeof(int),p.Name.StartsWith("LatticeBasis",StringComparison.Ordinal));
                        box.LostFocus+=DesignLostFocus;
                    }
                    control=box;
                }
                fields[p.Name]=control;AddLabel(AdvancedPanel,FieldLabel(p.Name),p.Name=="LatticeMinimumLpi"?(FrameworkElement)BuildLpiInput((TextBox)control,false,true):control);
            }
        }
        private void BuildInks()
        {
            inks.Clear();ChannelsPanel.Children.Clear();
            foreach(string ink in context.Configuration.Channels.LogicalInks)
            {
                var prior=design.Channels?.FirstOrDefault(c=>c.Ink==ink);
                var row=new InkControl {Ink=ink,FieldDemand=ToneSlider.Value,Angle=prior?.Angle??0,Manual=prior?.Angle.HasValue==true,Lpi=new TextBox {Text=prior?.Lpi.HasValue==true?N(prior.Lpi.Value):"",MinWidth=0},
                    U=new TextBox {Text=N(prior?.PhaseU??0),MinWidth=0},V=new TextBox {Text=N(prior?.PhaseV??0),MinWidth=0},Visible=new CheckBox {Content=ink,IsChecked=true},Primary=new CheckBox {Content=L("Primary"),IsChecked=prior?.Primary==true},
                    AngleSlider=new Slider {Minimum=0,Maximum=360,StepFrequency=.1},AngleText=new TextBlock(),Demand=new Slider {Minimum=0,Maximum=100,Value=ToneSlider.Value,StepFrequency=.1}};
                var panel=new StackPanel {Spacing=3};var header=new StackPanel {Orientation=Orientation.Horizontal,Spacing=10};header.Children.Add(new Windows.UI.Xaml.Shapes.Ellipse {Width=12,Height=12,Fill=new SolidColorBrush(InkColor(ink)),Stroke=new SolidColorBrush(Colors.Gray),StrokeThickness=1});header.Children.Add(row.Visible);header.Children.Add(row.Primary);panel.Children.Add(header);
                HookAngleInteraction(row.AngleSlider);
                panel.Children.Add(row.AngleText);panel.Children.Add(row.AngleSlider);
                row.AngleSlider.ValueChanged+=(s,e)=>{if(loading)return;row.Angle=e.NewValue;row.Manual=true;row.AngleText.Text=ink+" · "+N(row.Angle)+"°";Wheel.Invalidate();ScheduleDesign();};
                var numbers=new Grid {ColumnSpacing=6};for(int i=0;i<3;i++)numbers.ColumnDefinitions.Add(new ColumnDefinition());
                var values=new[]{row.Lpi,row.U,row.V};for(int i=0;i<3;i++)
                {
                    values[i].Header=i==0?"LPI":F("Phase",i==1?"U":"V");
                    FrameworkElement entry=i==0?BuildLpiInput(values[i],true):BuildPhaseInput(values[i]);
                    Grid.SetColumn(entry,i);numbers.Children.Add(entry);
                }panel.Children.Add(numbers);
                row.DemandText=new TextBlock {Text=F("Tone",N(row.Demand.Value)),TextWrapping=TextWrapping.Wrap};
                panel.Children.Add(row.DemandText);panel.Children.Add(row.Demand);
                row.Demand.ValueChanged+=(s,e)=>
                {
                    if(!loading){if(InputBox.SelectedIndex==2)row.PhotoIntensity=e.NewValue;else row.FieldDemand=e.NewValue;}
                    UpdateDemandLabel(row);if(!loading)ScheduleInput();
                };
                row.Visible.Checked+=VisibilityChanged;row.Visible.Unchecked+=VisibilityChanged;row.Primary.Checked+=InputCheckedDesign;row.Primary.Unchecked+=InputCheckedDesign;
                ToolTipService.SetToolTip(row.Demand,L("DemandHelp"));ToolTipService.SetToolTip(row.DemandText,L("DemandHelp"));ToolTipService.SetToolTip(row.Lpi,L("AutoLpiHelp"));
                ToolTipService.SetToolTip(row.Primary,L("PrimaryHelp"));
                row.Strength=new Slider {Minimum=0,Maximum=100,StepFrequency=.1,Value=100};
                row.StrengthText=new TextBlock {Text=F("Strength",100),TextWrapping=TextWrapping.Wrap};
                row.StrengthPanel=new StackPanel {Visibility=MonochromeBox.IsChecked==true?Visibility.Visible:Visibility.Collapsed};
                row.StrengthPanel.Children.Add(row.StrengthText);row.StrengthPanel.Children.Add(row.Strength);panel.Children.Add(row.StrengthPanel);
                ToolTipService.SetToolTip(row.Strength,L("StrengthHelp"));
                row.Strength.ValueChanged+=(s,e)=>{row.StrengthText.Text=F("Strength",N(e.NewValue));if(!loading)ScheduleView(true);};
                inks.Add(row);ChannelsPanel.Children.Add(panel);
            }
            UpdateDemandControls();
        }
        private void UpdateDemandLabel(InkControl row)
        {
            bool photo=InputBox.SelectedIndex==2;
            row.DemandText.Text=F(photo?"PhotoIntensity":"Tone",N(row.Demand.Value));
            string help=L(photo?"PhotoDemandHelp":"DemandHelp");
            ToolTipService.SetToolTip(row.Demand,help);ToolTipService.SetToolTip(row.DemandText,help);
        }
        private void UpdateDemandControls()
        {
            bool photo=InputBox.SelectedIndex==2;
            PhotoButton.IsEnabled=photo;
            bool enabled=photo||InputBox.SelectedIndex==0&&UseQuadBox.IsChecked!=true;
            bool previous=loading;loading=true;
            try
            {
                foreach(var row in inks)
                {
                    row.Demand.Value=photo?row.PhotoIntensity:row.FieldDemand;
                    row.Demand.IsEnabled=enabled;row.DemandText.Opacity=enabled?1:.5;UpdateDemandLabel(row);
                }
            }
            finally {loading=previous;}
        }
        private bool Joint=>SelectedAlgorithm=="Uniform Rosette"||SelectedAlgorithm=="Lattice-Based Screen Set"||SelectedAlgorithm=="Lattice-Based Screen Set / 2016";
        private bool Cvc=>SelectedAlgorithm=="AM Rosette / CV&C (2020)";
        private void UpdateAlgorithm()
        {
            string id=SelectedAlgorithm;bool precision=id=="Rational Supercell AM"||id=="Precision Rosette AM"||id=="Adaptive Precision AM"||id=="Balanced Rosette AM";
            foreach(var row in inks){row.AngleSlider.IsEnabled=row.Lpi.IsEnabled=!Joint&&!Cvc;row.U.IsEnabled=row.V.IsEnabled=!Cvc;row.Primary.IsEnabled=precision&&id!="Rational Supercell AM";}
            foreach(var p in fields)
            {
                bool enabled=!Cvc;
                if(p.Key.StartsWith("Lattice",StringComparison.Ordinal))enabled=id=="Lattice-Based Screen Set / 2016";
                else if(new[]{"ToneLevels","AngleAccuracy","FrequencyAccuracy","FrequencyDeviation"}.Contains(p.Key))enabled=precision;
                else if(p.Key=="PhaseSteps")enabled=id=="Balanced Rosette AM";
                else if(p.Key=="MinimumDotPixels")enabled=id=="Hybrid AM/FM";
                else if(p.Key=="AngleSet")enabled=!Joint&&!Cvc;
                else if(p.Key=="DotShape")enabled=!Cvc&&id!="Uniform Rosette";
                ((Control)p.Value).IsEnabled=enabled;
            }
            Wheel.Invalidate();
        }
        private ScreeningSelection ReadDesign()
        {
            var result=new ScreeningSelection();
            foreach(var p in typeof(ScreeningSelection).GetProperties().Where(p=>p.Name!="Channels"))
            {
                var c=(Control)fields[p.Name];if(!c.IsEnabled)continue;object value;
                if(c is ComboBox box)value=(box.SelectedItem as EditorChoice)?.Id;
                else if(c is CheckBox check)value=check.IsChecked==true;
                else {double number=Num(((TextBox)c).Text);if(p.PropertyType==typeof(int)&&(number!=Math.Truncate(number)||number<int.MinValue||number>int.MaxValue))throw new EditorException(F("InvalidValue",FieldLabel(p.Name)));value=p.PropertyType==typeof(int)?(object)(int)number:number;}
                p.SetValue(result,value);
            }
            result.Channels=inks.Select(c=>new ScreeningChannelSelection {Ink=c.Ink,Angle=c.AngleSlider.IsEnabled&&c.Manual?(double?)Quarter(c.Angle):null,Lpi=c.Lpi.IsEnabled&&!string.IsNullOrWhiteSpace(c.Lpi.Text)?(double?)Num(c.Lpi.Text):null,PhaseU=c.U.IsEnabled?Num(c.U.Text):0,PhaseV=c.V.IsEnabled?Num(c.V.Text):0,Primary=c.Primary.IsEnabled&&c.Primary.IsChecked==true}).ToList();return result;
        }
        private static ScreenDesignOptions CoreOptions(ScreeningSelection value)
        {
            var result=new ScreenDesignOptions();foreach(var p in typeof(ScreeningSelection).GetProperties().Where(p=>p.Name!="Channels"))typeof(ScreenDesignOptions).GetProperty(p.Name).SetValue(result,p.GetValue(value));
            result.Channels=value.Channels.Select(c=>new ScreenChannelOptions {Ink=c.Ink,Lpi=c.Lpi,Angle=c.Angle,PhaseU=c.PhaseU,PhaseV=c.PhaseV,Primary=c.Primary}).ToArray();result.Validate();return result;
        }
        private CapabilityOption Mode=>ModeBox.SelectedItem as CapabilityOption;
        private ScreenPreset Snapshot()
        {
            var mode=Mode;var dpi=mode.RasterResolutionDpi??mode.ResolutionDpi;
            if(mode.ScreenDropSizes==null||mode.ScreenBitDepth<=0||mode.ScreenDensity<=0)throw new EditorException(L("MissingMetadata"));
            var preset=new ScreenPreset {Id=presetId,Name=NameBox.Text.Trim(),Model=printer.Id,Mode=mode.Id,DpiX=dpi[0],DpiY=dpi[1],Drops=mode.ScreenDropSizes.ToArray(),Inks=inks.Select(i=>i.Ink).ToArray(),Algorithm=SelectedAlgorithm,Lpi=Num(LpiBox.Text),Angle=Quarter(rotation),Design=ReadDesign(),Display=new ScreenDisplaySelection {Monochrome=MonochromeBox.IsChecked==true,InkStrengths=inks.ToDictionary(c=>c.Ink,c=>c.Strength.Value)},Editor=CaptureEditorInput()};preset.Validate();CoreOptions(preset.Design);return preset;
        }
        private void UpdateAngles()
        {
            RotationText.Text=F("Rotation",N(rotation));RotationValueBox.Text=N(rotation);
            try
            {
                var dpi=Mode.RasterResolutionDpi??Mode.ResolutionDpi;var settings=CoreOptions(ReadDesign());
                var targets=ScreenInspection.TargetAngles(inks.Select(c=>c.Ink).ToArray(),Num(LpiBox.Text),Quarter(rotation),dpi[0],dpi[1],settings,SelectedAlgorithm=="AM Rosette"||SelectedAlgorithm=="Hybrid AM/FM");
                bool old=loading;loading=true;
                for(int i=0;i<inks.Count;i++){if(!inks[i].Manual)inks[i].Angle=targets[i];inks[i].AngleSlider.Value=Turn(inks[i].Angle);inks[i].AngleText.Text=inks[i].Ink+" · "+N(Turn(inks[i].Angle))+"°";}loading=old;Wheel.Invalidate();
            }
            catch(Exception){Wheel.Invalidate();}
        }
        private void ResetSetAngles(){foreach(var c in inks)c.Manual=false;UpdateAngles();}
        private void DrawWheel(CanvasControl sender,CanvasDrawEventArgs args)
        {
            var d=args.DrawingSession;float cx=(float)sender.ActualWidth/2,cy=(float)sender.ActualHeight/2,r=Math.Min(cx,cy)-30;
            Color text=ActualTheme==ElementTheme.Dark?Colors.WhiteSmoke:Colors.DimGray;
            using(var font=new CanvasTextFormat {FontSize=11,HorizontalAlignment=CanvasHorizontalAlignment.Center,VerticalAlignment=CanvasVerticalAlignment.Center})
            {
                d.DrawCircle(cx,cy,r,Colors.Gray,1);d.DrawCircle(cx,cy,r+9,Colors.Gray,5);
                for(int degrees=0;degrees<360;degrees+=5)
                {
                    double rad=degrees*Math.PI/180;float co=(float)Math.Cos(rad),si=(float)Math.Sin(rad);bool major=degrees%15==0;
                    d.DrawLine(cx+co*(r-(major?9:4)),cy-si*(r-(major?9:4)),cx+co*r,cy-si*r,text,major?1.2f:.6f);
                    if(major)d.DrawText(degrees+"°",cx+co*(r+24),cy-si*(r+24),text,font);
                }
                int count=Joint||Cvc?1:inks.Count;
                for(int i=0;i<count;i++)
                {
                    double rad=(Joint||Cvc?rotation:inks[i].Angle)*Math.PI/180;float co=(float)Math.Cos(rad),si=(float)Math.Sin(rad),rr=r-17-i*3;
                    var p=new Vector2(cx+co*rr,cy-si*rr);Color color=Joint||Cvc?Colors.SlateGray:InkColor(inks[i].Ink);
                    if(ActualTheme==ElementTheme.Dark&&color.R==0&&color.G==0&&color.B==0)color=Colors.LightGray;
                    d.DrawLine(new Vector2(cx,cy),p,color,2.5f);d.FillCircle(p,6,color);
                    d.DrawLine(p,new Vector2(p.X-co*10-si*4,p.Y+si*10-co*4),color,2);d.DrawLine(p,new Vector2(p.X-co*10+si*4,p.Y+si*10+co*4),color,2);
                    d.DrawText(Joint||Cvc?L("Set"):inks[i].Ink,p.X-co*17,p.Y+si*17,text,font);
                }
            }
        }
        private double PointerAngle(Point p)=>Turn(Math.Atan2(Wheel.ActualHeight/2-p.Y,p.X-Wheel.ActualWidth/2)*180/Math.PI);
        private void WheelPressed(object sender,PointerRoutedEventArgs e)
        {
            var p=e.GetCurrentPoint(Wheel).Position;double cx=Wheel.ActualWidth/2,cy=Wheel.ActualHeight/2,r=Math.Min(cx,cy)-30,dist=Math.Sqrt((p.X-cx)*(p.X-cx)+(p.Y-cy)*(p.Y-cy));wheelDrag=dist>r-4?-1:-2;
            if(wheelDrag==-2)
            {
                int count=Joint||Cvc?1:inks.Count;
                for(int i=count-1;i>=0;i--)
                {
                    double angle=Joint||Cvc?rotation:inks[i].Angle;
                    if(HitWheelArrow(p.X-cx,p.Y-cy,r-17-i*3,angle))
                        wheelDrag=Joint||Cvc?-1:i;
                }
            }
            if(wheelDrag!=-2){BeginAngleInteraction();lastWheelAngle=PointerAngle(p);Wheel.CapturePointer(e.Pointer);e.Handled=true;}
        }
        private void WheelMoved(object sender,PointerRoutedEventArgs e)
        {
            if(wheelDrag==-2)return;double angle=PointerAngle(e.GetCurrentPoint(Wheel).Position),delta=Delta(angle-lastWheelAngle);lastWheelAngle=angle;
            if(wheelDrag<0)RotationSlider.Value=Turn(rotation+delta);
            else {var c=inks[wheelDrag];c.Angle=Turn(c.Angle+delta);c.Manual=true;bool old=loading;loading=true;c.AngleSlider.Value=c.Angle;c.AngleText.Text=c.Ink+" · "+N(c.Angle)+"°";loading=old;Wheel.Invalidate();ScheduleDesign();}
            e.Handled=true;
        }
        private void WheelReleased(object sender,PointerRoutedEventArgs e){wheelDrag=-2;Wheel.ReleasePointerCapture(e.Pointer);EndAngleInteraction();}
        private void RotationChanged(object sender,Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if(loading)return;double delta=Delta(e.NewValue-rotation);rotation=e.NewValue;bool prior=loading;loading=true;
            foreach(var c in inks){c.Angle=Turn(c.Angle+delta);c.AngleSlider.Value=c.Angle;c.AngleText.Text=c.Ink+" · "+N(c.Angle)+"°";}loading=prior;
            RotationText.Text=F("Rotation",N(rotation));if(RotationValueBox.FocusState==FocusState.Unfocused)RotationValueBox.Text=N(rotation);Wheel.Invalidate();ScheduleDesign();
        }
        private void ModeChanged(object sender,SelectionChangedEventArgs e){if(!loading){UpdateAngles();ScheduleDesign();}}
        private void AlgorithmChanged(object sender,SelectionChangedEventArgs e){if(!loading){UpdateAlgorithm();UpdateAngles();ScheduleDesign();}}
        private void DesignLostFocus(object sender,RoutedEventArgs e){if(!loading){UpdateAngles();ScheduleDesign();}}
        private void InputCheckedDesign(object sender,RoutedEventArgs e){if(!loading)ScheduleDesign();}
        private void InputChanged(object sender,SelectionChangedEventArgs e){UpdateDemandControls();if(!loading)ScheduleInput();}
        private void InputChecked(object sender,RoutedEventArgs e){UpdateDemandControls();if(!loading)ScheduleDesign();}
        private void InputLostFocus(object sender,RoutedEventArgs e){if(!loading)ScheduleInput();}
        private void ViewLostFocus(object sender,RoutedEventArgs e){if(!loading){try{double value=Num(RegionBox.Text);if(value<=0)throw new EditorException(L("PositiveSize"));regionMm=value;ScheduleView();}catch(Exception error){ShowError(error);}}}
        private void MonochromeChanged(object sender,RoutedEventArgs e)
        {
            foreach(var ink in inks)ink.StrengthPanel.Visibility=MonochromeBox.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            if(!loading)ScheduleView(true);
        }
        private void SetDisplay(ScreenDisplaySelection display)
        {
            bool previous=loading;loading=true;MonochromeBox.IsChecked=display?.Monochrome==true;
            foreach(var ink in inks)
            {
                double strength;
                ink.Strength.Value=display?.InkStrengths!=null&&display.InkStrengths.TryGetValue(ink.Ink,out strength)?strength:100;
                ink.StrengthText.Text=F("Strength",N(ink.Strength.Value));
                ink.StrengthPanel.Visibility=MonochromeBox.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            }
            loading=previous;
        }
        private void VisibilityChanged(object sender,RoutedEventArgs e){if(!loading)ScheduleView(true);}
        private void PointViewChanged(object sender,SelectionChangedEventArgs e){if(!loading){StopPlayback();Micro.Invalidate();}}
        private void ToneChanged(object sender,Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if(loading)return;loading=true;foreach(var c in inks){c.FieldDemand=e.NewValue;if(InputBox.SelectedIndex!=2)c.Demand.Value=e.NewValue;}loading=false;ToneText.Text=F("Tone",N(e.NewValue));ScheduleInput();
        }
        private void ToggleAdvanced(object sender,RoutedEventArgs e)=>AdvancedPanel.Visibility=AdvancedPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        private async Task LoadSavedAsync(){var presets=await ScreenPresetStore.ListAsync(context.PrinterUri,context.QueueName);bool previous=loading;loading=true;SavedBox.ItemsSource=presets;SavedBox.SelectedItem=null;loading=previous;}
        private async void SavedChanged(object sender,SelectionChangedEventArgs e){if(!loading&&SavedBox.SelectedItem is ScreenPreset preset)await LoadPresetValueAsync(preset);}
        private async Task LoadPresetValueAsync(ScreenPreset preset)
        {
            try
            {
                StopPlayback();preset.Validate();CoreOptions(preset.Design);if(preset.Model!=printer.Id||!preset.Inks.SequenceEqual(context.Configuration.Channels.LogicalInks))throw new EditorException(L("InvalidPreset"));
                var mode=printer.Modes.First(m=>m.Id==preset.Mode);var dpi=mode.RasterResolutionDpi??mode.ResolutionDpi;
                if(mode.ScreenDropSizes==null||!mode.ScreenDropSizes.SequenceEqual(preset.Drops)||dpi[0]!=preset.DpiX||dpi[1]!=preset.DpiY)throw new EditorException(L("InvalidPreset"));
                loading=true;ModeBox.SelectedItem=((IEnumerable<CapabilityOption>)ModeBox.ItemsSource).FirstOrDefault(m=>m.Id==mode.Id)??((IEnumerable<CapabilityOption>)ModeBox.ItemsSource).First(m=>ScreenPresetStore.SameRaster(m,mode));SelectAlgorithm(preset.Algorithm);NameBox.Text=preset.Name;presetId=preset.Id;design=Clone(preset.Design);LpiBox.Text=N(preset.Lpi);rotation=preset.Angle;RotationSlider.Value=rotation;
                fields.Clear();AdvancedPanel.Children.Clear();BuildAdvanced();BuildInks();SetDisplay(preset.Display);UpdateAlgorithm();UpdateAngles();loading=false;await RestoreEditorInputAsync(preset.Editor);ScheduleDesign();ScheduleView(true);
            }
            catch(Exception error){loading=false;ShowError(error);}
        }
        private async void OpenPreset(object sender,RoutedEventArgs e)
        {try{var picker=new FileOpenPicker();picker.FileTypeFilter.Add(".json");var file=await picker.PickSingleFileAsync();if(file!=null)await LoadPresetValueAsync(ScreenJson.Read<ScreenPreset>(await FileIO.ReadTextAsync(file)));}catch(Exception error){ShowError(error);}}
        private async Task<ScreenPreset> SaveCurrentAsync()
        {
            StopPlayback();await EnsureThumbnailFrameAsync();var preset=Snapshot();if(DesignKey(preset)!=validDesignKey)throw new EditorException(L("Wait"));
            preset.MicrostructurePng=await CapturePresetThumbnailAsync(preset);
            var folder=await ScreenPresetStore.FolderAsync(context.PrinterUri,context.QueueName);var file=await folder.CreateFileAsync(Guid.NewGuid().ToString("N")+".tmp",CreationCollisionOption.FailIfExists);
            try {await FileIO.WriteTextAsync(file,ScreenJson.Write(preset));await file.RenameAsync(preset.Id+".json",NameCollisionOption.ReplaceExisting);}catch{try{await file.DeleteAsync();}catch{}throw;}
            return preset;
        }
        private async void SavePreset(object sender,RoutedEventArgs e){try{var preset=await SaveCurrentAsync();await LoadSavedAsync();StatusText.Text=F("Saved",preset.Name);}catch(Exception error){ShowError(error);}}
        private void DuplicatePreset(object sender,RoutedEventArgs e){presetId=Guid.NewGuid().ToString("N");NameBox.Text+=L("Copy");}
        private async void ExportPreset(object sender,RoutedEventArgs e)
        {try{StopPlayback();await EnsureThumbnailFrameAsync();var preset=Snapshot();if(DesignKey(preset)!=validDesignKey)throw new EditorException(L("Wait"));preset.MicrostructurePng=await CapturePresetThumbnailAsync(preset);var picker=new FileSavePicker {SuggestedFileName=preset.Name};picker.FileTypeChoices.Add(L("PresetName"),new[]{".json"});var file=await picker.PickSaveFileAsync();if(file!=null)await FileIO.WriteTextAsync(file,ScreenJson.Write(preset));}catch(Exception error){ShowError(error);}}
        private async void ApplyClicked(object sender,RoutedEventArgs e)
        {try{var preset=await SaveCurrentAsync();var original=printer.Modes.First(m=>m.Id==context.Configuration.Printer.Mode);if(!ScreenPresetStore.Compatible(preset,printer,original,context.Configuration.Channels.LogicalInks))throw new EditorException(L("InvalidPreset"));Finish(preset.Id);await ApplicationView.GetForCurrentView().TryConsolidateAsync();}catch(Exception error){ShowError(error);}}
        private async void CloseClicked(object sender,RoutedEventArgs e){Finish(null);await ApplicationView.GetForCurrentView().TryConsolidateAsync();}
        private void Finish(string id){if(finished)return;finished=true;Stop();completion.TrySetResult(id);}
        private void ShowError(Exception error){ManagerLogger.WriteException("Screen editor",error);StatusText.Text=error is EditorException?error.Message:L(error.Message.StartsWith("No lattice screen set",StringComparison.Ordinal)?"NoLattice":"Error");StatusText.Foreground=new SolidColorBrush(Colors.OrangeRed);BusyRing.IsActive=false;}
    }
}
