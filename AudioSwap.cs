// AudioSwap - a tiny tray app that switches the default Windows sound output.
// Left-click the tray icon  -> switch to the next device in your hot-swap list.
// Right-click               -> pick any device, choose which ones are hot-swappable, autostart, exit.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioSwap
{
    // ---------------- Core Audio COM interop ----------------
    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Explicit)]
    struct PROPVARIANT
    {
        [FieldOffset(0)] public short vt;
        [FieldOffset(8)] public IntPtr p;
        [FieldOffset(16)] public IntPtr p2;
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        int GetCount(out int c);
        int GetAt(int i, out PROPERTYKEY key);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        int Commit();
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        int OpenPropertyStore(int access, out IPropertyStore props);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetState(out int state);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        int GetCount(out int count);
        int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    // Undocumented but long-stable interface used by every audio switcher to set the default device.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a);
        int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int b, IntPtr a);
        int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a, IntPtr b);
        int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int b, IntPtr a, IntPtr c);
        int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a);
        int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a);
        int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a);
        int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a, IntPtr b);
        int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr a, IntPtr b);
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    class PolicyConfigClient { }

    class Device { public string Id; public string Name; }

    static class Audio
    {
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

        static PROPERTYKEY FriendlyName = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

        public static List<Device> List()
        {
            var result = new List<Device>();
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            IMMDeviceCollection col;
            Marshal.ThrowExceptionForHR(en.EnumAudioEndpoints(0 /*render*/, 1 /*active*/, out col));
            int n; col.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; col.Item(i, out d);
                string id; d.GetId(out id);
                string name = id;
                IPropertyStore ps;
                if (d.OpenPropertyStore(0, out ps) == 0)
                {
                    PROPVARIANT pv;
                    if (ps.GetValue(ref FriendlyName, out pv) == 0)
                    {
                        if (pv.p != IntPtr.Zero) name = Marshal.PtrToStringUni(pv.p);
                        PropVariantClear(ref pv);
                    }
                }
                result.Add(new Device { Id = id, Name = name });
            }
            return result;
        }

        public static string DefaultId()
        {
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                IMMDevice d;
                if (en.GetDefaultAudioEndpoint(0, 1 /*multimedia*/, out d) != 0) return null;
                string id; d.GetId(out id); return id;
            }
            catch { return null; }
        }

        public static void SetDefault(string id)
        {
            var pc = (IPolicyConfig)new PolicyConfigClient();
            for (int role = 0; role < 3; role++) pc.SetDefaultEndpoint(id, role); // console, multimedia, communications
        }
    }

    // ---------------- Tray app ----------------
    class App : ApplicationContext
    {
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioSwap");
        static readonly string SwapFile = Path.Combine(Dir, "hotswap.txt");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        NotifyIcon tray;
        ContextMenuStrip menu;
        System.Windows.Forms.Timer poll;
        HashSet<string> swap = new HashSet<string>();
        string lastDefault;
        Icon currentIcon;

        public App()
        {
            LoadSwap();
            menu = new ContextMenuStrip();
            menu.Opening += delegate { BuildMenu(); };
            tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Cycle(); };
            poll = new System.Windows.Forms.Timer { Interval = 1500 };
            poll.Tick += delegate { Refresh(false); };
            poll.Start();
            Refresh(true);
        }

        void LoadSwap()
        {
            try { if (File.Exists(SwapFile)) foreach (var l in File.ReadAllLines(SwapFile)) if (l.Trim() != "") swap.Add(l.Trim()); }
            catch { }
        }

        void SaveSwap()
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllLines(SwapFile, new List<string>(swap).ToArray()); }
            catch { }
        }

        void Cycle()
        {
            List<Device> all;
            try { all = Audio.List(); } catch { return; }
            var pool = all.FindAll(d => swap.Contains(d.Id));
            if (pool.Count < 2) pool = all; // nothing configured yet -> cycle through everything
            if (pool.Count == 0) return;
            string cur = Audio.DefaultId();
            int idx = pool.FindIndex(d => d.Id == cur);
            var next = pool[(idx + 1) % pool.Count];
            Switch(next.Id);
        }

        void Switch(string id)
        {
            try { Audio.SetDefault(id); } catch (Exception ex) { tray.ShowBalloonTip(3000, "AudioSwap", "Couldn't switch: " + ex.Message, ToolTipIcon.Error); }
            Refresh(true);
        }

        void Refresh(bool force)
        {
            string id = Audio.DefaultId();
            if (!force && id == lastDefault) return;
            lastDefault = id;
            string name = "No output device";
            try { foreach (var d in Audio.List()) if (d.Id == id) name = d.Name; } catch { }
            string tip = "Sound: " + name;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            var old = currentIcon;
            currentIcon = MakeIcon(IsHeadphones(name));
            tray.Icon = currentIcon;
            if (old != null) { DestroyIcon(old.Handle); old.Dispose(); }
        }

        static bool IsHeadphones(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("headphone") || n.Contains("headset") || n.Contains("bud") || n.Contains("ear") || n.Contains("airpod");
        }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        static bool LightTaskbar()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    return v is int && (int)v == 1;
                }
            }
            catch { return false; }
        }

        static Icon MakeIcon(bool headphones)
        {
            // Draw a Windows icon-font glyph: E7F6 = headphones, E7F5 = speakers
            string glyph = headphones ? "" : "";
            string fontName = "Segoe Fluent Icons";
            using (var test = new InstalledFontCollection())
            {
                bool found = false;
                foreach (var f in test.Families) if (f.Name == fontName) { found = true; break; }
                if (!found) fontName = "Segoe MDL2 Assets";
            }
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font(fontName, 20f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(LightTaskbar() ? Color.Black : Color.White))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var size = g.MeasureString(glyph, font);
                g.DrawString(glyph, font, brush, (32 - size.Width) / 2, (32 - size.Height) / 2 + 1);
            }
            var icon = Icon.FromHandle(bmp.GetHicon());
            bmp.Dispose();
            return icon;
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            List<Device> all;
            try { all = Audio.List(); } catch { all = new List<Device>(); }
            string cur = Audio.DefaultId();

            var header = new ToolStripMenuItem("Switch to") { Enabled = false };
            menu.Items.Add(header);
            foreach (var d in all)
            {
                var dev = d;
                var item = new ToolStripMenuItem(dev.Name) { Checked = dev.Id == cur };
                item.Click += delegate { Switch(dev.Id); };
                menu.Items.Add(item);
            }

            menu.Items.Add(new ToolStripSeparator());
            var swapMenu = new ToolStripMenuItem("Left-click swaps between...");
            foreach (var d in all)
            {
                var dev = d;
                var item = new ToolStripMenuItem(dev.Name) { Checked = swap.Contains(dev.Id), CheckOnClick = true };
                item.CheckedChanged += delegate
                {
                    if (item.Checked) swap.Add(dev.Id); else swap.Remove(dev.Id);
                    SaveSwap();
                };
                swapMenu.DropDownItems.Add(item);
            }
            swapMenu.DropDownItems.Add(new ToolStripSeparator());
            swapMenu.DropDownItems.Add(new ToolStripMenuItem("(none checked = cycle through all)") { Enabled = false });
            menu.Items.Add(swapMenu);

            var auto = new ToolStripMenuItem("Start with Windows") { Checked = AutoStart, CheckOnClick = true };
            auto.CheckedChanged += delegate { AutoStart = auto.Checked; };
            menu.Items.Add(auto);

            var settings = new ToolStripMenuItem("Windows sound settings");
            settings.Click += delegate { try { System.Diagnostics.Process.Start("ms-settings:sound"); } catch { } };
            menu.Items.Add(settings);

            menu.Items.Add(new ToolStripSeparator());
            var exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { tray.Visible = false; Application.Exit(); };
            menu.Items.Add(exit);
        }

        static bool AutoStart
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("AudioSwap") != null;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("AudioSwap", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("AudioSwap", false);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tray.Visible = false; tray.Dispose(); poll.Dispose(); }
            base.Dispose(disposing);
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, "AudioSwap_SingleInstance", out created))
            {
                if (!created) return;
                if (args.Length > 0 && args[0] == "--list")
                {
                    // Diagnostic: print devices to a file
                    var sb = new System.Text.StringBuilder();
                    string def = Audio.DefaultId();
                    foreach (var d in Audio.List()) sb.AppendLine((d.Id == def ? "* " : "  ") + d.Name);
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "audioswap-list.txt"), sb.ToString());
                    return;
                }
                Application.EnableVisualStyles();
                Application.Run(new App());
            }
        }
    }
}
