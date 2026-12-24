using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Claude Pet")]
[assembly: System.Reflection.AssemblyProduct("Claude Pet")]

namespace ClaudePet
{
    static class Program
    {
        public const string PipeName = "ClaudePet_Notify";

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [STAThread]
        static int Main(string[] args)
        {
            // Claude Code hook'u: ClaudePet.exe --notify  (stdin'de hook JSON'u)
            if (args.Length > 0 && args[0] == "--notify")
            {
                try { RunNotify(); } catch { }
                return 0; // hook asla hata vermesin
            }
            // Animasyonları ekrana dokunmadan resme çiz: ClaudePet.exe --render-test klasör
            if (args.Length > 1 && args[0] == "--render-test")
            {
                PetAnimator.RenderTest(args[1]);
                return 0;
            }
            // Elle deneme: ClaudePet.exe --say "Başlık" "Mesaj"
            if (args.Length > 0 && args[0] == "--say")
            {
                Send(args.Length > 1 ? args[1] : "Claude", args.Length > 2 ? args[2] : "");
                return 0;
            }

            // Claude'un (MSIX) korumalı alanı içinden açıldıysak, Windows'ta normal
            // program olarak yeniden aç: yoksa başlangıç kaydı / ayarlar alana hapsolur.
            if (InsidePackage() && Environment.GetEnvironmentVariable("CLAUDEPET_NO_ESCAPE") != "1")
            {
                try
                {
                    Process.Start("explorer.exe", "\"" + Application.ExecutablePath + "\"");
                    return 0;
                }
                catch { }
            }

            bool created;
            using (var mutex = new Mutex(true, "ClaudePet_SingleInstance", out created))
            {
                if (!created) return 0; // zaten açık
                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.Run(new PetForm());
            }
            return 0;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFullName(ref int length, StringBuilder name);

        static bool InsidePackage()
        {
            try
            {
                int len = 0;
                int rc = GetCurrentPackageFullName(ref len, null);
                return rc != 15700; // 15700 = APPMODEL_ERROR_NO_PACKAGE
            }
            catch { return false; } // eski Windows: paket yok
        }

        static void RunNotify()
        {
            string json;
            using (var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
                json = reader.ReadToEnd();

            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            if (data == null) { Log("bos/gecersiz JSON"); return; }

            string evt = Get(data, "hook_event_name");
            Log(evt + " " + Get(data, "notification_type") + " cwd=" + Get(data, "cwd"));
            string folder = FolderName(Get(data, "cwd"));
            string sid = Get(data, "session_id");
            if (sid.Length == 0) sid = "?";
            string title, body;

            // İş başladı / yarıda kaldı: emote laptopu açar / kapatır
            if (evt == "UserPromptSubmit") { SendRaw("@start " + sid); return; }
            if (evt == "StopFailure" || evt == "Interrupt" || evt == "SessionEnd") { SendRaw("@end " + sid); return; }

            if (evt == "Stop")
            {
                title = "İş bitti ✓";
                body = Shorten(Get(data, "last_assistant_message"), 110);
            }
            else // Notification
            {
                string type = Get(data, "notification_type");
                if (type == "permission_prompt") title = "İzin bekliyorum";
                else if (type == "idle_prompt") title = "Seni bekliyorum";
                else title = "Claude";
                body = Shorten(Get(data, "message"), 110);
            }
            if (folder.Length > 0) title = title + "  ·  " + folder;
            if (evt == "Stop") SendRaw("@stop " + sid + "\n" + Clean(title) + "\n" + Clean(body));
            else SendRaw("@note " + sid + "\n" + Clean(title) + "\n" + Clean(body));
        }

        static void Send(string title, string body)
        {
            SendRaw(Clean(title) + "\n" + Clean(body));
        }

        static void SendRaw(string msg)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    pipe.Connect(700); // emote kapalıysa sessizce vazgeç
                    byte[] bytes = Encoding.UTF8.GetBytes(msg);
                    pipe.Write(bytes, 0, bytes.Length);
                    pipe.Flush();
                }
                Log("  -> emote'a gonderildi");
            }
            catch (Exception ex) { Log("  -> gonderilemedi: " + ex.Message); }
        }

        // Son bildirimler: C:\dev\claude-pet\notify.log
        static void Log(string line)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notify.log");
                if (File.Exists(path) && new FileInfo(path).Length > 100000) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
            }
            catch { }
        }

        public static bool ClaudeIsForeground()
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                return Process.GetProcessById((int)pid).ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static string Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static string FolderName(string cwd)
        {
            if (string.IsNullOrEmpty(cwd)) return "";
            try { return Path.GetFileName(cwd.TrimEnd('\\', '/')); } catch { return ""; }
        }

        static string Clean(string s)
        {
            return Regex.Replace(s ?? "", @"\s+", " ").Trim();
        }

        static string Shorten(string s, int max)
        {
            s = Regex.Replace(s ?? "", @"[`*#>_]", "");
            s = Clean(s);
            return s.Length <= max ? s : s.Substring(0, max - 1).TrimEnd() + "…";
        }
    }

    class PetForm : Form
    {
        // Microsoft Store / MSIX Claude uygulaması (sürümden bağımsız)
        const string ClaudeAppId = @"shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "ClaudePet";

        public static readonly Color BodyColor = PetAnimator.Body;

        // 5 dk hareketsizlikte uyu (CLAUDEPET_SLEEP_MS ile değiştirilebilir)
        static readonly int SleepAfterMs = EnvInt("CLAUDEPET_SLEEP_MS", 5 * 60 * 1000);
        static int EnvInt(string name, int def)
        {
            int v; return int.TryParse(Environment.GetEnvironmentVariable(name), out v) ? v : def;
        }

        readonly string settingsPath;
        readonly System.Windows.Forms.Timer animTimer = new System.Windows.Forms.Timer();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly ToolTip tip = new ToolTip();
        readonly BubbleForm bubble;
        readonly PetAnimator pet = new PetAnimator(Environment.TickCount);

        // Ayarlar
        bool quietWhenFront;  // Claude öndeyken balon gösterme
        bool locked;          // yeri sabit mi

        // Fare
        bool mouseDown, dragged;
        double awakeUntil;    // bildirim gelince balon kapanana kadar uyumasın
        Point downScreen, grabOffset;

        // Son çizilen kare
        List<Cell> lastCells;
        Rectangle lastWindow;
        bool rendered;

        public PetForm()
        {
            settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "claude-pet.ini");

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Cursor = Cursors.Hand;
            Text = "Claude Pet";

            pet.Scale = 6;
            Point? saved = LoadSettings();
            pet.Pos = saved.HasValue && IsOnScreen(saved.Value) ? Clamp(saved.Value) : DefaultLocation();
            pet.Anchor = pet.BoxPos;
            pet.Landed = SaveSettings;
            Bounds = new Rectangle(pet.BoxPos, pet.BoxSize);

            // Ekran çözünürlüğü / görev çubuğu / monitör değişirse içeride kal
            SystemEvents.DisplaySettingsChanged += delegate { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)KeepInside); };
            SystemEvents.UserPreferenceChanged += delegate { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)KeepInside); };

            UpdateTooltip();
            BuildMenu();

            bubble = new BubbleForm();
            bubble.Clicked += delegate { bubble.HideBubble(); OpenClaude(); };

            animTimer.Interval = 50;
            animTimer.Tick += delegate { Step(); };
            animTimer.Start();

            Thread t = new Thread(PipeLoop);
            t.IsBackground = true;
            t.Start();
        }

        // Alt+Tab'da görünmesin; saydamlık piksel piksel (katmanlı pencere)
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x80000; // WS_EX_TOOLWINDOW | WS_EX_LAYERED
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnShown(EventArgs e) { base.OnShown(e); Step(); }

        void UpdateTooltip()
        {
            tip.SetToolTip(this, locked ? "Claude'u aç  (yeri sabit)" : "Claude'u aç");
        }

        // ================= Animasyon döngüsü =================
        void Step()
        {
            CheckMovedByOthers();
            DropStaleWork();

            int idleMs = IdleMs();
            if (pet.State == PetAnimator.Mode.Idle && !pet.Working && idleMs > SleepAfterMs && !mouseDown && clock.Elapsed.TotalSeconds > awakeUntil) pet.Sleep();
            else if (pet.State == PetAnimator.Mode.Sleeping && idleMs < 1500) pet.Wake();

            pet.CursorDir = CursorDir();
            pet.Update(clock.Elapsed.TotalSeconds);
            Render();

            int want = pet.Busy ? 15 : 50;
            if (animTimer.Interval != want) animTimer.Interval = want;
        }

        // İmleç yakındaysa ona doğru bak
        int CursorDir()
        {
            Rectangle r = PetRect();
            Point m = Control.MousePosition;
            int dx = m.X - (r.Left + r.Width / 2), dy = m.Y - (r.Top + r.Height / 2);
            if (Math.Abs(dx) > 700 || Math.Abs(dy) > 450) return 0;
            return dx > 35 ? 1 : dx < -35 ? -1 : 0;
        }

        // Yeri başka bir şey yüzünden değiştiyse: sabitse geri dön, değilse orada kal
        void CheckMovedByOthers()
        {
            if (!rendered || mouseDown || pet.State == PetAnimator.Mode.Returning) return;
            RECT r;
            if (!GetWindowRect(Handle, out r)) return;
            int dx = r.L - lastWindow.X, dy = r.T - lastWindow.Y;
            if (dx == 0 && dy == 0) return;
            if (Math.Abs(dx) > 20000 || Math.Abs(dy) > 20000) return; // simge durumu
            pet.Pos = Clamp(new Point(pet.BoxPos.X + dx, pet.BoxPos.Y + dy));
            lastCells = null;
            if (locked) pet.StartReturn();
            else { pet.Anchor = pet.BoxPos; SaveSettings(); }
        }

        Rectangle PetRect() { return new Rectangle(pet.BoxPos, pet.BoxSize); }

        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        static int IdleMs()
        {
            var info = new LASTINPUTINFO();
            info.cbSize = (uint)Marshal.SizeOf(info);
            if (!GetLastInputInfo(ref info)) return 0;
            return Environment.TickCount - (int)info.dwTime;
        }

        // ================= Ekrana çizim: yer + boyut + resim tek seferde =================
        struct RECT { public int L, T, R, B; }
        struct XY { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref XY pos, ref XY size, IntPtr src, ref XY srcPos, int key, ref BLEND blend, int flags);

        static bool Same(List<Cell> a, List<Cell> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].R != b[i].R || a[i].C != b[i].C) return false;
            return true;
        }

        void Render()
        {
            if (!IsHandleCreated || IsDisposed) return;
            List<Cell> cells = pet.Draw();
            if (Same(cells, lastCells)) return;
            Rectangle b = PetAnimator.Bounds(cells);

            using (var bmp = new Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp)) PetAnimator.Paint(g, cells, b.X, b.Y);
                IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
                IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hb);
                var pos = new XY { X = b.X, Y = b.Y };
                var size = new XY { X = b.Width, Y = b.Height };
                var zero = new XY();
                var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
                bool ok = UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref zero, 0, ref blend, 2);
                SelectObject(mem, old); DeleteObject(hb); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
                if (!ok) return;
            }
            lastCells = cells;
            lastWindow = b;
            rendered = true;
        }

        // ================= Bildirimler (named pipe) =================
        void PipeLoop()
        {
            while (true)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In))
                    {
                        server.WaitForConnection();
                        string msg;
                        using (var reader = new StreamReader(server, Encoding.UTF8))
                            msg = reader.ReadToEnd();
                        if (!IsHandleCreated) continue;
                        if (msg.StartsWith("@"))
                        {
                            BeginInvoke((MethodInvoker)delegate { HandleCommand(msg); });
                            continue;
                        }
                        string[] parts = msg.Split(new[] { '\n' }, 2);
                        string title = parts[0];
                        string body = parts.Length > 1 ? parts[1] : "";
                        BeginInvoke((MethodInvoker)delegate { ShowNotification(title, body); });
                    }
                }
                catch { Thread.Sleep(500); }
            }
        }

        // Çalışan Claude oturumları: oturum -> son haber zamanı
        readonly Dictionary<string, double> working = new Dictionary<string, double>();
        const double StaleSec = 60 * 60;   // bir saat ses gelmezse bitmiş say

        // "@start sid" / "@stop sid\nbaşlık\nmetin" / "@note sid\nbaşlık\nmetin" / "@end sid"
        void HandleCommand(string msg)
        {
            string[] lines = msg.Split(new[] { '\n' }, 3);
            string[] head = lines[0].Split(new[] { ' ' }, 2);
            string cmd = head[0], sid = head.Length > 1 ? head[1].Trim() : "?";
            string title = lines.Length > 1 ? lines[1] : "", body = lines.Length > 2 ? lines[2] : "";
            double now = clock.Elapsed.TotalSeconds;

            if (cmd == "@start")
            {
                working[sid] = now;
                bubble.HideBubble();          // yeni iş: eski "iş bitti" balonu gitsin
                pet.StartWork();
            }
            else if (cmd == "@stop" || cmd == "@end")
            {
                working.Remove(sid);
                bool last = working.Count == 0;
                if (last) pet.StopWork(cmd == "@stop");
                if (cmd == "@stop") ShowNotification(title, body, !last);
            }
            else if (cmd == "@note")
            {
                if (working.ContainsKey(sid)) working[sid] = now;
                ShowNotification(title, body, true);
            }
        }

        void DropStaleWork()
        {
            if (working.Count == 0) return;
            double now = clock.Elapsed.TotalSeconds;
            var old = new List<string>();
            foreach (var kv in working) if (now - kv.Value > StaleSec) old.Add(kv.Key);
            foreach (string s in old) working.Remove(s);
            if (working.Count == 0) pet.StopWork(false);
        }

        void ShowNotification(string title, string body) { ShowNotification(title, body, true); }

        // animate: false ise zıplama/el sallama yok (laptopu kapatıp zaten sevinecek)
        void ShowNotification(string title, string body, bool animate)
        {
            if (quietWhenFront && Program.ClaudeIsForeground()) return;
            if (pet.State == PetAnimator.Mode.Sleeping) pet.State = PetAnimator.Mode.Idle;
            TopMost = false; TopMost = true; // emote'u da en öne al
            Rectangle at = pet.State == PetAnimator.Mode.Returning ? new Rectangle(pet.Anchor, pet.BoxSize) : PetRect();
            bubble.ShowBubble(title, body, at, 15000);
            awakeUntil = clock.Elapsed.TotalSeconds + 15;
            if (!animate) return;
            if (pet.Working) pet.Wave(false, 1.5);   // laptop başında: tek elle selam
            else { pet.Hop(3); pet.Wave(true, 1.5); }
        }

        // ================= Fare: sürükle = taşı, tıkla = Claude'u aç =================
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (pet.State == PetAnimator.Mode.Sleeping) pet.State = PetAnimator.Mode.Idle;
            mouseDown = true;
            dragged = false;
            downScreen = Control.MousePosition;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!mouseDown) return;
            if (!dragged && (Control.MouseButtons & MouseButtons.Left) == 0) { mouseDown = false; return; }
            Point p = Control.MousePosition;
            if (!dragged)
            {
                if (Math.Abs(p.X - downScreen.X) + Math.Abs(p.Y - downScreen.Y) < 4) return;
                dragged = true;                          // dönerken havada da yakalanabilir
                grabOffset = new Point(p.X - pet.BoxPos.X, p.Y - pet.BoxPos.Y);
                bubble.HideBubble();
                pet.StartDrag();
            }
            pet.Pos = Clamp(new Point(p.X - grabOffset.X, p.Y - grabOffset.Y), p);
            if (animTimer.Interval != 15) animTimer.Interval = 15;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !mouseDown) return;
            mouseDown = false;
            if (dragged) Drop();
            else if (pet.State != PetAnimator.Mode.Returning)
            {
                bubble.HideBubble();
                pet.Hop(1);
                pet.Wave(false, 0.7);
                OpenClaude();
            }
        }

        // Sürükleme yarıda kesilirse (başka pencere fareyi alırsa) havada kalmasın
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (mouseDown && dragged && !Capture)
            {
                mouseDown = false;
                Drop();
            }
        }

        void Drop()
        {
            dragged = false;
            if (locked) { pet.StartReturn(); return; }   // sabitse paraşüt / jetpack ile döner
            pet.State = PetAnimator.Mode.Idle;
            pet.Anchor = pet.BoxPos;
            pet.Hop(1);
            SaveSettings();
        }

        void OpenClaude()
        {
            try
            {
                Process.Start("explorer.exe", ClaudeAppId);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Claude açılamadı:\n" + ex.Message, "Claude Pet");
            }
        }

        // ================= Sağ tık menüsü =================
        void BuildMenu()
        {
            var menu = new ContextMenuStrip();

            menu.Items.Add("Claude'u aç", null, delegate { OpenClaude(); });
            menu.Items.Add(new ToolStripSeparator());

            var lockItem = new ToolStripMenuItem("Yerini sabitle");
            lockItem.Checked = locked;
            lockItem.Click += delegate
            {
                locked = !locked;
                lockItem.Checked = locked;
                if (locked && pet.State != PetAnimator.Mode.Returning)
                {
                    pet.Anchor = pet.BoxPos;
                    pet.Hop(1); pet.Wave(true, 0.9);
                }
                UpdateTooltip();
                SaveSettings();
            };
            menu.Items.Add(lockItem);

            var sizeMenu = new ToolStripMenuItem("Boyut");
            AddSize(sizeMenu, "Küçük", 4);
            AddSize(sizeMenu, "Orta", 6);
            AddSize(sizeMenu, "Büyük", 9);
            menu.Items.Add(sizeMenu);

            var startup = new ToolStripMenuItem("Windows açılınca başlat");
            startup.Checked = IsStartupEnabled();
            startup.Click += delegate
            {
                SetStartup(!startup.Checked);
                startup.Checked = IsStartupEnabled();
            };
            menu.Items.Add(startup);

            var quiet = new ToolStripMenuItem("Claude öndeyken balon gösterme");
            quiet.Checked = quietWhenFront;
            quiet.Click += delegate
            {
                quietWhenFront = !quietWhenFront;
                quiet.Checked = quietWhenFront;
                SaveSettings();
            };
            menu.Items.Add(quiet);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Kapat", null, delegate { Close(); });

            menu.Opening += delegate
            {
                foreach (ToolStripMenuItem it in sizeMenu.DropDownItems)
                    it.Checked = (int)it.Tag == pet.Scale;
            };
            ContextMenuStrip = menu;
        }

        void AddSize(ToolStripMenuItem parent, string label, int s)
        {
            var item = new ToolStripMenuItem(label);
            item.Tag = s;
            item.Click += delegate
            {
                // Ayakların altı aynı yerde kalsın
                if (pet.State == PetAnimator.Mode.Returning) pet.FinishReturn();
                Rectangle r = PetRect();
                pet.Scale = s;
                pet.Pos = Clamp(new Point(r.Left + r.Width / 2 - pet.BoxSize.Width / 2, r.Bottom - pet.BoxSize.Height));
                pet.Anchor = pet.BoxPos;
                SaveSettings();
            };
            parent.DropDownItems.Add(item);
        }

        static bool IsStartupEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        static void SetStartup(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue(RunName, false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ayar değiştirilemedi:\n" + ex.Message, "Claude Pet");
            }
        }

        // ================= Konum / ayar kaydı =================
        // Biçim: x,y,boyut,sessiz,sabit,v2   (x,y = sabitse sabit yer)
        Point? LoadSettings()
        {
            try
            {
                if (!File.Exists(settingsPath)) return null;
                string[] p = File.ReadAllText(settingsPath).Trim().Split(',');
                if (p.Length >= 3)
                {
                    int s = int.Parse(p[2]);
                    if (s >= 2 && s <= 20) pet.Scale = s;
                }
                if (p.Length >= 4) quietWhenFront = p[3] == "1";
                if (p.Length >= 5) locked = p[4] == "1";
                int x = int.Parse(p[0]), y = int.Parse(p[1]);
                // Eski sürümde pencere 2 satır daha kısaydı: ayaklar aynı yerde kalsın
                if (p.Length < 6) y -= 2 * pet.Scale;
                return new Point(x, y);
            }
            catch { return null; }
        }

        void SaveSettings()
        {
            Point p = locked || pet.State == PetAnimator.Mode.Returning ? pet.Anchor : pet.BoxPos;
            try
            {
                File.WriteAllText(settingsPath, p.X + "," + p.Y + "," + pet.Scale + "," +
                    (quietWhenFront ? "1" : "0") + "," + (locked ? "1" : "0") + ",v2");
            }
            catch { }
        }

        bool IsOnScreen(Point p)
        {
            var r = new Rectangle(p, pet.BoxSize);
            foreach (Screen s in Screen.AllScreens)
                if (s.WorkingArea.IntersectsWith(r)) return true;
            return false;
        }

        // Emote'u bir ekranın kullanılabilir alanına (görev çubuğu hariç) sığdır.
        // Ekran: verilen noktanın (sürüklerken imlecin) olduğu ekran.
        Point Clamp(Point p, Point screenPoint)
        {
            Rectangle wa = Screen.FromPoint(screenPoint).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(p.X, wa.Right - pet.BoxSize.Width));
            int y = Math.Max(wa.Top, Math.Min(p.Y, wa.Bottom - pet.BoxSize.Height));
            return new Point(x, y);
        }

        Point Clamp(Point p)
        {
            return Clamp(p, new Point(p.X + pet.BoxSize.Width / 2, p.Y + pet.BoxSize.Height / 2));
        }

        void KeepInside()
        {
            if (mouseDown) return;
            Point anchor = IsOnScreen(pet.Anchor) ? Clamp(pet.Anchor) : DefaultLocation();
            if (pet.State == PetAnimator.Mode.Returning)
            {
                if (anchor != pet.Anchor) { pet.Anchor = anchor; pet.FinishReturn(); SaveSettings(); }
                return;
            }
            if (locked)
            {
                if (anchor == pet.Anchor && pet.BoxPos == anchor) return;
                pet.Anchor = anchor;
                if (!IsOnScreen(pet.BoxPos)) pet.FinishReturn();
                else pet.StartReturn();
            }
            else
            {
                pet.Pos = IsOnScreen(pet.BoxPos) ? Clamp(pet.BoxPos) : DefaultLocation();
                pet.Anchor = pet.BoxPos;
            }
            SaveSettings();
        }

        Point DefaultLocation()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            return new Point(wa.Right - pet.BoxSize.Width - 40, wa.Bottom - pet.BoxSize.Height);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            animTimer.Stop();
            SaveSettings();
            base.OnFormClosing(e);
        }
    }

    // Emote'un üstünde çıkan piksel tarzı konuşma balonu
    class BubbleForm : Form
    {
        public event EventHandler Clicked;

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        static readonly Color Bg = Color.FromArgb(32, 32, 32);
        static readonly Color TextColor = Color.FromArgb(236, 236, 236);
        const int Pad = 12, Border = 3, MaxTextWidth = 260;

        readonly System.Windows.Forms.Timer hideTimer = new System.Windows.Forms.Timer();
        readonly Font titleFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        readonly Font bodyFont = new Font("Segoe UI", 9.5f);
        string title = "", body = "";
        Size titleSize, bodySize;

        public BubbleForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Bg;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            hideTimer.Tick += delegate { HideBubble(); };
        }

        // Odak çalmasın, Alt+Tab'da görünmesin
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        public void ShowBubble(string t, string b, Rectangle pet, int ms)
        {
            title = t ?? "";
            body = b ?? "";
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            titleSize = TextRenderer.MeasureText(title, titleFont, new Size(MaxTextWidth, 0), flags);
            bodySize = body.Length > 0
                ? TextRenderer.MeasureText(body, bodyFont, new Size(MaxTextWidth, 0), flags)
                : Size.Empty;

            int w = Math.Max(titleSize.Width, bodySize.Width) + Pad * 2;
            int h = titleSize.Height + (body.Length > 0 ? bodySize.Height + 4 : 0) + Pad * 2;
            Size = new Size(w, h);

            // Emote'un üstüne ortala, ekrandan taşmasın
            Rectangle wa = Screen.FromRectangle(pet).WorkingArea;
            int x = pet.Left + pet.Width / 2 - w / 2;
            int y = pet.Top - h - 6;
            if (y < wa.Top) y = pet.Bottom + 6;
            x = Math.Max(wa.Left + 4, Math.Min(x, wa.Right - w - 4));
            Location = new Point(x, y);

            Invalidate();
            if (!Visible) Show();
            TopMost = true;
            // Diğer "üstte" pencerelerin de üstüne çık (odak çalmadan)
            SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
            Refresh();
            hideTimer.Stop();
            hideTimer.Interval = ms;
            hideTimer.Start();
        }

        public void HideBubble()
        {
            hideTimer.Stop();
            if (Visible) Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Bg);
            using (var pen = new Pen(PetForm.BodyColor, Border))
            {
                pen.Alignment = System.Drawing.Drawing2D.PenAlignment.Inset;
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, title, titleFont,
                new Rectangle(Pad, Pad, MaxTextWidth, titleSize.Height), PetForm.BodyColor, flags);
            if (body.Length > 0)
                TextRenderer.DrawText(g, body, bodyFont,
                    new Rectangle(Pad, Pad + titleSize.Height + 4, MaxTextWidth, bodySize.Height), TextColor, flags);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && Clicked != null) Clicked(this, EventArgs.Empty);
            else if (e.Button == MouseButtons.Right) HideBubble();
        }
    }
}
