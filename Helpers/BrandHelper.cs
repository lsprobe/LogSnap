using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace ITDiagnosticsTool.Helpers
{
    // Central place for the product name and the embedded brand artwork.
    // Icons live under Icons\logsnap_en_files\ and are compiled as EmbeddedResource,
    // so they load no matter what the working directory is.
    public static class BrandHelper
    {
        public const string AppName    = "LogSnap";
        public const string AppVersion = "v1.0";
        public const string AppTitle   = "LogSnap v1.0";
        public const string Tagline    = "PC diagnostics and log analysis";

        // Brand colors (taken from the logo)
        public static readonly Color BrandBlue  = Color.FromArgb(26, 160, 232);
        public static readonly Color BrandGreen = Color.FromArgb(132, 212, 59);

        private static Icon _appIcon;
        private static Image _logoMark;
        private static MemoryStream _logoStream; // must stay alive for Image.FromStream

        // Window / taskbar icon (.ico, multi-resolution)
        public static Icon AppIcon
        {
            get
            {
                if (_appIcon == null) _appIcon = LoadIcon("logsnap_en_app_icon.ico");
                return _appIcon;
            }
        }

        // Square logo mark for in-app headers (PNG)
        public static Image LogoMark
        {
            get
            {
                if (_logoMark == null) _logoMark = LoadImage("logsnap_en_icon_1024.png");
                return _logoMark;
            }
        }

        private static Image _logoLs, _logoLsFaint;

        // Transparent "LS" mark (Logo1.png, white background removed).
        public static Image LogoLs
        {
            get { if (_logoLs == null) _logoLs = LoadBitmap("logsnap_ls.png"); return _logoLs; }
        }

        // Faint (~33%) transparent "LS" mark for a subtle watermark.
        public static Image LogoLsFaint
        {
            get { if (_logoLsFaint == null) _logoLsFaint = LoadBitmap("logsnap_ls_faint.png"); return _logoLsFaint; }
        }

        // Loads an embedded PNG into a standalone Bitmap (copies pixels, no lingering stream).
        private static Image LoadBitmap(string endsWith)
        {
            try
            {
                Stream s = OpenResource(endsWith);
                if (s == null) return null;
                using (s) using (var tmp = Image.FromStream(s)) return new Bitmap(tmp);
            }
            catch { return null; }
        }

        private static Icon LoadIcon(string endsWith)
        {
            try
            {
                Stream s = OpenResource(endsWith);
                if (s != null) using (s) return new Icon(s);
            }
            catch { }
            return null;
        }

        private static Image LoadImage(string endsWith)
        {
            try
            {
                Stream s = OpenResource(endsWith);
                if (s == null) return null;
                _logoStream = new MemoryStream();
                byte[] buf = new byte[8192];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) _logoStream.Write(buf, 0, n);
                s.Dispose();
                _logoStream.Position = 0;
                return Image.FromStream(_logoStream);
            }
            catch { }
            return null;
        }

        private static Stream OpenResource(string endsWith)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in asm.GetManifestResourceNames())
                if (name.EndsWith(endsWith, StringComparison.OrdinalIgnoreCase))
                    return asm.GetManifestResourceStream(name);
            return null;
        }
    }
}
