using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Microsoft.Graphics.Canvas;
using pyToneRIP.Models;

namespace pyToneRIP
{
    public sealed partial class ScreenEditorPage
    {
        private bool playing,playbackPaused;
        private ScreenPreset playbackRequest,playbackSource;
        private readonly Queue<Action> playbackFrames=new Queue<Action>();
        private const int PlaybackCapacity=20;
        private const int PlaybackStartupFrames=2;
        private double playbackCadenceSeconds;
        private long playbackProductionStarted;
        private bool playbackStarted;
        private double playbackNextRotation;
        private double playbackRequestRotation;
        private const double PlaybackStep=2;
        private CanvasRenderTarget previousMacro,previousMicro,nextMacroView,nextMicroView;
        private readonly Stopwatch transitionClock=new Stopwatch();
        private double transitionSeconds=.2,transitionFraction=1;
        private TaskCompletionSource<bool> transitionCompleted;

        private void UpdatePlaybackButton()
        {
            PlaybackIcon.Symbol=playing?Symbol.Pause:Symbol.Play;
            ToolTipService.SetToolTip(PlaybackButton,L(playing?"PauseRotation":"PlayRotation"));
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(PlaybackButton,L(playing?"PauseRotation":"PlayRotation"));
        }
        private void TogglePlayback(object sender,RoutedEventArgs e)
        {
            if(playing){PausePlayback();return;}
            if(playbackPaused)
            {
                playing=true;playbackPaused=false;UpdatePlaybackButton();
                if(transitionCompleted!=null)
                {transitionClock.Start();CompositionTarget.Rendering+=PlaybackTick;}
                else TryPresentPlaybackFrame();
                if(playbackRequest!=null&&!rendering)playbackProductionStarted=Stopwatch.GetTimestamp();
                if(!rendering)QueuePlaybackFrame();
                if(pending&&!renderTimer.IsEnabled)renderTimer.Start();
                return;
            }
            if(microBitmap==null||validDesignKey==null||rendering||pending||AngleInteractionActive){StatusText.Text=L("Wait");return;}
            playing=true;playbackStarted=false;transitionSeconds=.2;playbackCadenceSeconds=0;playbackProductionStarted=0;playbackSource=Snapshot();playbackNextRotation=rotation;UpdatePlaybackButton();QueuePlaybackFrame();
        }
        private void PausePlayback()
        {
            playing=false;playbackPaused=true;
            // Keep both textures and the last displayed blend fraction. Stopping
            // must not dispose the transition and reveal its future endpoint.
            CompositionTarget.Rendering-=PlaybackTick;transitionClock.Stop();renderTimer.Stop();
            BusyRing.IsActive=false;UpdatePlaybackButton();
        }
        private void QueuePlaybackFrame()
        {
            if(!playing||stopped||playbackRequest!=null||playbackFrames.Count>=PlaybackCapacity)return;
            var preset=Clone(playbackSource);playbackRequestRotation=Turn(playbackNextRotation+PlaybackStep);
            playbackNextRotation=playbackRequestRotation;
            preset.Angle=Quarter(playbackRequestRotation);
            foreach(var c in preset.Design.Channels)
                if(c.Angle.HasValue)c.Angle=Quarter(c.Angle.Value+PlaybackStep);
            playbackSource=preset;playbackRequest=preset;
            playbackProductionStarted=Stopwatch.GetTimestamp();
            // Completed CPU frames have a bounded queue. Only the serialized
            // render worker accesses the screen cache; GPU textures are created
            // on presentation, not retained for the whole frame queue.
            pending=true;if(!renderTimer.IsEnabled)renderTimer.Start();
        }
        private void BufferPlaybackFrame(Action present)
        {
            if((!playing&&!playbackPaused)||stopped)return;
            // Include dispatcher/timer delays as well as CPU work. A cache hit
            // must not make presentation outrun the actual producer cadence.
            if(playbackProductionStarted!=0)
            {
                double elapsed=(Stopwatch.GetTimestamp()-playbackProductionStarted)/(double)Stopwatch.Frequency;
                playbackCadenceSeconds=playbackCadenceSeconds<=0?elapsed:(playbackCadenceSeconds+elapsed)*.5;
                playbackProductionStarted=0;
            }
            playbackFrames.Enqueue(present);
            TryPresentPlaybackFrame();
            QueuePlaybackFrame();
        }
        private void TryPresentPlaybackFrame()
        {
            if(!playing||stopped||transitionCompleted!=null||playbackFrames.Count==0)return;
            // Keep a reserve before starting so variable screen construction
            // times do not immediately exhaust the presentation queue.
            if(!playbackStarted&&playbackFrames.Count<PlaybackStartupFrames)return;
            playbackStarted=true;
            try {playbackFrames.Dequeue()();}
            catch(Exception error){StopPlayback();ShowError(error);}
        }
        private void SetPlaybackRotation(double angle)
        {
            double delta=Delta(angle-rotation);bool old=loading;loading=true;
            rotation=angle;RotationSlider.Value=angle;RotationValueBox.Text=N(angle);
            foreach(var c in inks)
            {
                c.Angle=Turn(c.Angle+delta);c.AngleSlider.Value=c.Angle;
                c.AngleText.Text=c.Ink+" · "+N(c.Angle)+"°";
            }
            RotationText.Text=F("Rotation",N(angle));loading=old;Wheel.Invalidate();
        }
        private CanvasRenderTarget CaptureView(bool macro)
        {
            var view=macro?Macro:Micro;
            var target=new CanvasRenderTarget(CanvasDevice.GetSharedDevice(),(float)Math.Max(1,view.ActualWidth),(float)Math.Max(1,view.ActualHeight),view.Dpi);
            using(var d=target.CreateDrawingSession())
                if(macro)DrawMacroFrame(d,view.ActualWidth,view.ActualHeight);
                else DrawMicroStructure(d,view.ActualWidth,view.ActualHeight,centerX,centerY,microZoom,PointViewBox.SelectedIndex==1);
            return target;
        }
        private void CapturePreviousFrame()
        {
            previousMacro=CaptureView(true);
            try {previousMicro=CaptureView(false);}
            catch {previousMacro.Dispose();previousMacro=null;throw;}
        }
        private void BeginPlaybackTransition(long computationMs)
        {
            try {nextMacroView=CaptureView(true);nextMicroView=CaptureView(false);}
            catch {CompletePlaybackTransition();throw;}
            // Pace against the current producer cadence, not the slowest old
            // frame. Fast calculations can present five two-degree steps/sec.
            double productionSeconds=playbackCadenceSeconds>0?playbackCadenceSeconds:computationMs/1000.0;
            transitionSeconds=Math.Max(.2,productionSeconds*1.15);
            transitionFraction=0;transitionCompleted=new TaskCompletionSource<bool>();
            transitionClock.Restart();CompositionTarget.Rendering+=PlaybackTick;
        }
        private void PlaybackTick(object sender,object e)
        {
            if(!playing)return;
            transitionFraction=Math.Min(1,transitionClock.Elapsed.TotalSeconds/transitionSeconds);
            // Keep the angle readout on the actual prepared two-degree frame.
            // Only the image blend interpolates; angle and wheel move by 2 degrees.
            Macro.Invalidate();Micro.Invalidate();
            if(transitionFraction>=1)CompletePlaybackTransition();
        }
        private bool DrawPlayback(CanvasDrawingSession drawing,double width,double height,bool macro)
        {
            var before=macro?previousMacro:previousMicro;var after=macro?nextMacroView:nextMicroView;
            if(before==null||after==null||transitionCompleted==null)return false;
            var bounds=new Rect(0,0,width,height);
            drawing.DrawImage(before,bounds,before.Bounds,1);
            drawing.DrawImage(after,bounds,after.Bounds,(float)transitionFraction);
            return true;
        }
        private void CompletePlaybackTransition()
        {
            CompositionTarget.Rendering-=PlaybackTick;transitionClock.Stop();transitionFraction=1;
            previousMacro?.Dispose();previousMicro?.Dispose();nextMacroView?.Dispose();nextMicroView?.Dispose();
            previousMacro=previousMicro=nextMacroView=nextMicroView=null;
            var completion=transitionCompleted;transitionCompleted=null;
            completion?.TrySetResult(true);
            if(!stopped){RotationText.Text=F("Rotation",N(rotation));Macro.Invalidate();Micro.Invalidate();Wheel.Invalidate();}
            if(playing){TryPresentPlaybackFrame();if(!rendering)QueuePlaybackFrame();}
        }
        private void StopPlayback()
        {
            if(!playing&&!playbackPaused&&transitionCompleted==null&&playbackRequest==null)return;
            playing=false;playbackPaused=false;playbackRequest=playbackSource=null;playbackFrames.Clear();playbackCadenceSeconds=0;playbackProductionStarted=0;pending=false;renderTimer.Stop();
            viewCancel?.Cancel();preparationCancel.Cancel();preparationCancel.Dispose();preparationCancel=new CancellationTokenSource();
            CompletePlaybackTransition();UpdatePlaybackButton();
            if(!stopped)BusyRing.IsActive=false;
        }
    }
}
