using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ZXing;

namespace AILink
{
    /// <summary>Local QR code decoding (no network upload).</summary>
    public static class QrDecoder
    {
        public static string DecodeFile(string path)
        {
            try
            {
                using (var bmp = new Bitmap(path)) return DecodeBitmap(bmp);
            }
            catch { return null; }
        }

        public static string DecodeClipboard()
        {
            try
            {
                if (!Clipboard.ContainsImage()) return null;
                var img = Clipboard.GetImage();
                if (img == null) return null;
                using (var bmp = new Bitmap(img)) return DecodeBitmap(bmp);
            }
            catch { return null; }
        }

        public static string DecodeBitmap(Bitmap bmp)
        {
            try
            {
                var reader = new BarcodeReaderGeneric();
                reader.Options.PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.QR_CODE };
                reader.Options.TryHarder = true;
                var src = ToLuminance(bmp);
                var res = reader.Decode(src);
                return res == null ? null : res.Text;
            }
            catch { return null; }
        }

        private static RGBLuminanceSource ToLuminance(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int stride = data.Stride;
            var raw = new byte[stride * h];
            Marshal.Copy(data.Scan0, raw, 0, raw.Length);
            bmp.UnlockBits(data);
            var px = new byte[w * h * 3];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(raw, y * stride, px, y * w * 3, w * 3);
            return new RGBLuminanceSource(px, w, h, RGBLuminanceSource.BitmapFormat.BGR24);
        }
    }
}
