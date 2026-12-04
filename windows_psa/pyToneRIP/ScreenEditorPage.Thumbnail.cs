using System;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Microsoft.Graphics.Canvas;
using pyToneRIP.Models;

namespace pyToneRIP
{
    public sealed partial class ScreenEditorPage
    {
        private string frameDisplaySignature;
        private async Task<string> CapturePresetThumbnailAsync(ScreenPreset preset)
        {
            if(microBitmap==null||microCodes==null||frameDisplaySignature!=ScreenJson.Write(preset.Display)||DesignKey(preset)!=validDesignKey)
                throw new EditorException(L("Wait"));
            const int side=160;
            double nativeSide=Math.Max(1,Math.Min(64,Math.Min(codeWidth,codeHeight*rasterDx/rasterDy))-4);
            using(var target=new CanvasRenderTarget(CanvasDevice.GetSharedDevice(),side,side,96))
            {
                // Use the completed frame's own centre, even if a new camera update is pending.
                using(var drawing=target.CreateDrawingSession())
                    DrawMicroStructure(drawing,side,side,codeLeft+codeWidth/2.0,codeTop+codeHeight/2.0,side/nativeSide,PointViewBox.SelectedIndex==1);
                byte[] pixels=target.GetPixelBytes();
                using(var stream=new InMemoryRandomAccessStream())
                {
                    var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,side,side,96,96,pixels);
                    await encoder.FlushAsync();
                    if(stream.Size>ScreenPresetThumbnail.MaxBytes)throw new EditorException(L("Error"));
                    var png=new byte[(int)stream.Size];
                    using(var reader=new DataReader(stream.GetInputStreamAt(0)))
                    {await reader.LoadAsync((uint)png.Length);reader.ReadBytes(png);}
                    return Convert.ToBase64String(png);
                }
            }
        }
    }
}
