using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace ClaudePet
{
    // Çizilecek tek renk dikdörtgen (ekran pikseli)
    struct Cell
    {
        public Rectangle R;
        public Color C;
    }

    // Emote'un bütün animasyonu. Pencereden bağımsız: saat dışarıdan verilir,
    // çıktı ekran koordinatında renkli karelerdir.
    //
    // Izgara: 1 hücre = boyut/2 piksel. Gövde 16 hücre geniş, 16 hücre yüksek (bacaklar dahil).
    // Hücre (0,0) = dururken gövdenin sol üst köşesi.
    class PetAnimator
    {
        public enum Mode { Idle, Dragging, Returning, Sleeping }
        enum Eyes { Normal, Wide, Happy, Closed }

        // Emote'un kutusu (boyut birimiyle): üstte 3 satır boşluk, 2 sütun kol payı
        public const int Cols = 12, Rows = 11, TopRows = 3;

        public static readonly Color Body = Color.FromArgb(217, 119, 87);
        static readonly Color Eye = Color.FromArgb(20, 16, 16);
        static readonly Color ChuteRed = Color.FromArgb(190, 87, 63);
        static readonly Color ChuteCream = Color.FromArgb(233, 219, 189);
        static readonly Color Rope = Color.FromArgb(132, 132, 132);
        static readonly Color Metal = Color.FromArgb(139, 139, 139);
        static readonly Color MetalDark = Color.FromArgb(104, 102, 100);
        static readonly Color FlameYellow = Color.FromArgb(238, 184, 78);
        static readonly Color FlameOrange = Color.FromArgb(214, 110, 52);
        static readonly Color Smoke = Color.FromArgb(142, 142, 142);
        static readonly Color ZColor = Color.FromArgb(245, 205, 185);
        static readonly Color LidLight = Color.FromArgb(200, 200, 207);
        static readonly Color LidEdge = Color.FromArgb(150, 150, 159);
        static readonly Color BaseTop = Color.FromArgb(122, 122, 131);
        static readonly Color BaseDark = Color.FromArgb(82, 82, 90);
        static readonly Color GlowA = Color.FromArgb(234, 152, 122);
        static readonly Color GlowB = Color.FromArgb(228, 141, 111);

        // --- Dışarıdan verilenler ---
        public int Scale = 6;
        public PointF Pos;          // kutunun sol üstü (ekran pikseli)
        public Point Anchor;        // sabit yer
        public int CursorDir;       // -1 / 0 / 1
        public Mode State = Mode.Idle;
        public Action Landed;       // dönüş bitti

        readonly Random rng;
        double now, last;           // saniye

        public PetAnimator(int seed) { rng = new Random(seed); }

        public double Now { get { return now; } }
        public Size BoxSize { get { return new Size(Cols * Scale, Rows * Scale); } }
        public Point BoxPos { get { return new Point((int)Math.Round(Pos.X), (int)Math.Round(Pos.Y)); } }
        // Akıcı kare hızı gerekiyor mu
        public bool Busy
        {
            get { return State == Mode.Dragging || State == Mode.Returning || now < hopEnd || now < waveEnd || now < workAnimEnd || parts.Count > 0; }
        }

        // ================= Çalışma: laptop açıp yazıyor =================
        bool working, closing, cheerAfter, reopen, thinking;
        double openStart, closeStart, phaseEnd, thinkStart, workAnimEnd;
        int thinkDir = 1;
        const double OpenDur = 0.42, CloseDur = 0.40;

        public bool Working { get { return working; } }

        public void StartWork()
        {
            if (State == Mode.Sleeping) State = Mode.Idle;
            if (working && !closing) return;
            working = true; closing = false; cheerAfter = false;
            openStart = now; workAnimEnd = now + OpenDur;
            thinking = false; phaseEnd = now + OpenDur + 2.5 + rng.NextDouble() * 2.5;
        }

        // cheer: kapağı kapatınca sevinsin
        public void StopWork(bool cheer)
        {
            if (!working) { if (cheer) { Hop(3); Wave(true, 1.5); } return; }
            if (!closing) { closing = true; closeStart = now; workAnimEnd = now + CloseDur; }
            cheerAfter |= cheer;
        }

        void WorkStep()
        {
            if (!working) return;
            if (closing)
            {
                if (now < closeStart + CloseDur) return;
                working = closing = false;
                if (cheerAfter) { Hop(3); Wave(true, 1.5); }
                nextIdle = now + 20 + rng.Next(20);
            }
            else if (now >= phaseEnd)
            {   // yaz... dur, düşün... yaz
                thinking = !thinking;
                if (thinking) { thinkStart = now; thinkDir = rng.Next(2) == 0 ? -1 : 1; }
                phaseEnd = now + (thinking ? 1.0 + rng.NextDouble() * 1.0 : 2.5 + rng.NextDouble() * 3.0);
            }
        }

        // ================= Küçük hareketler =================
        double hopStart, hopEnd, waveEnd, blinkAt = 3, blinkEnd, lookEnd, nextIdle = 14, sleepStart;
        bool waveBoth;
        int lookDir;

        public void Hop(int times) { hopStart = now; hopEnd = now + times * 0.26; }
        public void Wave(bool both, double sec) { waveBoth = both; waveEnd = now + sec; }
        public void Sleep() { State = Mode.Sleeping; sleepStart = now; }
        public void Wake()
        {
            State = Mode.Idle;
            Hop(2); Wave(true, 0.7);
            nextIdle = now + 20 + rng.Next(20);
        }

        void IdleActions()
        {
            if (now < nextIdle) return;
            switch (rng.Next(4))
            {
                case 0: Wave(false, 1.3); break;
                case 1: Hop(2); break;
                case 2: lookDir = rng.Next(2) == 0 ? -1 : 1; lookEnd = now + 1.2; break;
                default: Hop(1); Wave(true, 0.9); break;
            }
            nextIdle = now + 20 + rng.Next(25);
        }

        // ================= Sürükleme =================
        float dragVx;
        PointF dragLast;
        double dragStart;

        public void StartDrag()
        {
            State = Mode.Dragging;
            dragStart = now; dragVx = 0; dragLast = Pos;
        }

        // ================= Dönüş =================
        //  Yukarıdan bırakıldıysa paraşüt, değilse jetpack.
        bool chute;
        double flightStart, travel;   // travel: süzülme / yükselme süresi
        PointF from;
        double nextSmoke;
        bool landed;
        double openFall, hover;

        const double ChuteOpen = 0.45;
        const double JetHold = 0.10, JetIgnite = 0.32, JetDescend = 0.85;

        public void StartReturn()
        {
            float dx = Anchor.X - Pos.X, dy = Anchor.Y - Pos.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 0.5) { State = Mode.Idle; return; }
            if (dist < 2 * Scale)
            {   // birkaç piksel kaymış: küçük bir zıplamayla yerine
                Pos = Anchor; State = Mode.Idle; Hop(1);
                if (Landed != null) Landed();
                return;
            }
            from = Pos;
            chute = dy > 10 * Scale;
            flightStart = now;
            landed = false;
            nextSmoke = 0;
            State = Mode.Returning;
            if (chute)
            {
                openFall = Math.Min(12 * Scale, dy * 0.3);
                travel = Clamp(Math.Max(Math.Abs(dx) / 330.0, (dy - openFall) / 190.0), 1.6, 5.5);
            }
            else
            {
                hover = 8.5 * Scale;
                travel = Clamp(1.2 + dist * 0.0016, 1.4, 2.8);
            }
        }

        public void FinishReturn()
        {
            Pos = Anchor; State = Mode.Idle; parts.Clear();
        }

        static double Clamp(double v, double a, double b) { return Math.Max(a, Math.Min(b, v)); }
        static double Smooth(double t) { t = Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

        double LandTime { get { return chute ? ChuteOpen + travel : JetHold + JetIgnite + travel + JetDescend; } }

        // Uçuşun t anındaki yeri
        PointF PathAt(double t)
        {
            if (t >= LandTime) return Anchor;
            if (chute)
            {
                if (t < ChuteOpen)
                {   // paraşüt açılana kadar biraz düşer
                    double k = t / ChuteOpen;
                    return new PointF(from.X, (float)(from.Y + openFall * k * (1.6 - 0.6 * k)));
                }
                double g = (t - ChuteOpen) / travel;
                double y0 = from.Y + openFall;
                return new PointF((float)(from.X + (Anchor.X - from.X) * Smooth(g)),
                                  (float)(y0 + (Anchor.Y - y0) * (0.85 * g + 0.15 * Smooth(g))));
            }
            double up = t - JetHold - JetIgnite;
            float topY = (float)(Anchor.Y - hover);
            float sink = Scale * 1.2f;                    // ateşlerken hafif çöker
            if (up < 0)
                return new PointF(from.X, from.Y + sink * (float)Smooth(Math.Max(0, t - JetHold) / JetIgnite));
            if (up < travel)
            {
                double e = Smooth(Math.Pow(up / travel, 0.8));
                return new PointF((float)(from.X + (Anchor.X - from.X) * e),
                                  (float)(from.Y + sink + (topY - from.Y - sink) * e));
            }
            double d = (up - travel) / JetDescend;
            return new PointF(Anchor.X, (float)(topY + hover * (0.45 * d + 0.55 * d * d)));
        }

        // ================= Duman / toz =================
        class Part
        {
            public float X, Y, Vx, Vy;
            public double Born, Life;
            public float Size;         // hücre
        }
        readonly List<Part> parts = new List<Part>();

        void Emit(double cx, double cy, double vx, double vy, double life, float size)
        {
            float u = Scale / 2f;
            parts.Add(new Part {
                X = (float)(Pos.X + 4 * u + cx * u), Y = (float)(Pos.Y + TopRows * Scale + cy * u),
                Vx = (float)(vx * u), Vy = (float)(vy * u), Born = now, Life = life, Size = size });
        }

        void Dust()
        {
            Emit(-3, 14, -11, -3, 0.50, 3f); Emit(-1, 15, -8, -1, 0.42, 2.4f);
            Emit(19, 14, 11, -3, 0.50, 3f); Emit(17, 15, 8, -1, 0.42, 2.4f);
        }

        // ================= Zaman adımı =================
        public void Update(double t)
        {
            last = now; now = t;
            double dt = Math.Max(0.001, now - last);
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                Part p = parts[i];
                if (now - p.Born > p.Life) { parts.RemoveAt(i); continue; }
                float f = (float)dt;
                p.X += p.Vx * f; p.Y += p.Vy * f;
            }

            if (now >= blinkAt) { blinkEnd = now + 0.13; blinkAt = now + 2.5 + rng.NextDouble() * 3.5; }

            WorkStep();
            if (State == Mode.Idle && !working) IdleActions();
            else if (State == Mode.Dragging)
            {
                float v = (Pos.X - dragLast.X) / (float)dt;
                dragLast = Pos;
                dragVx += (v - dragVx) * (float)Math.Min(1, dt * 9);
            }
            else if (State == Mode.Returning)
            {
                double ft = now - flightStart;
                Pos = PathAt(ft);
                if (!chute && ft > JetHold && ft < LandTime)
                {
                    if (nextSmoke == 0) nextSmoke = ft;
                    while (ft >= nextSmoke)
                    {
                        nextSmoke += 0.06;
                        bool strong = LongFlame(ft);
                        double j = rng.Next(-1, 2) * 0.6;
                        double y = strong ? 22 : 19;
                        Emit(-3 + j, y, 0, 3, 0.62, 3f);
                        Emit(19 + j, y, 0, 3, 0.62, 3f);
                    }
                }
                if (!landed && ft >= LandTime) { landed = true; Dust(); if (Landed != null) Landed(); }
                if (ft >= LandTime + (chute ? 1.35 : 1.15)) { State = Mode.Idle; nextIdle = now + 15 + rng.Next(20); }
            }
        }

        bool LongFlame(double ft)
        {
            double up = ft - JetHold - JetIgnite;
            return up >= 0 && up < travel * 0.42;
        }

        // ================= Çizim =================
        List<Cell> outp;
        int ox, oy;            // hücre (0,0)'ın ekran pikseli
        double lean, pivot;    // satır kayması: eğilme

        int Px(int c) { return (int)Math.Floor(c * Scale / 2.0); }

        void Box(int x, int y, int w, int h, Color c)
        {
            int r = y;
            while (r < y + h)
            {
                int sh = Shift(r), e = r + 1;
                while (e < y + h && Shift(e) == sh) e++;
                outp.Add(new Cell { R = Rectangle.FromLTRB(ox + Px(x + sh), oy + Px(r), ox + Px(x + sh + w), oy + Px(e)), C = c });
                r = e;
            }
        }
        // Parçalanmadan, bütün olarak kayan kutu (göz, kol, ayak)
        void Solid(int x, int y, int w, int h, int row, Color c)
        {
            int sh = Shift(row);
            outp.Add(new Cell { R = Rectangle.FromLTRB(ox + Px(x + sh), oy + Px(y), ox + Px(x + sh + w), oy + Px(y + h)), C = c });
        }
        int Shift(int row) { return lean == 0 ? 0 : (int)Math.Round(-lean * (row - pivot) / 8.0); }

        void Line(int x0, int y0, int x1, int y1, Color c)
        {
            int n = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
            for (int i = 0; i <= n; i++)
                Box((int)Math.Round(x0 + (x1 - x0) * (double)i / n), (int)Math.Round(y0 + (y1 - y0) * (double)i / n), 1, 1, c);
        }

        void DrawEyes(Eyes e, int dir, int top)
        {
            foreach (int x0 in new[] { 2, 12 })
            {
                int x = x0 + dir;
                if (e == Eyes.Normal) Solid(x, top, 2, 2, top, Eye);
                else if (e == Eyes.Wide) Solid(x, top, 2, 3, top, Eye);
                else if (e == Eyes.Closed) Solid(x, top + 1, 2, 1, top, Eye);
                else { Solid(x, top, 2, 1, top, Eye); Solid(x - 1, top + 1, 1, 1, top, Eye); Solid(x + 2, top + 1, 1, 1, top, Eye); }
            }
        }

        // legs: dört bacağın uzunluğu; kollar: yukarıda mı
        void DrawBody(int dy, bool leftUp, bool rightUp, int[] legs, Eyes eyes, int eyeDir)
        {
            Box(0, dy, 16, 12, Body);
            Solid(-4, dy + (leftUp ? -4 : 4), 4, leftUp ? 6 : 4, dy + (leftUp ? 1 : 6), Body);
            Solid(16, dy + (rightUp ? -4 : 4), 4, rightUp ? 6 : 4, dy + (rightUp ? 1 : 6), Body);
            int[] lx = { 0, 4, 10, 14 };
            for (int i = 0; i < 4; i++) if (legs[i] > 0) Solid(lx[i], dy + 12, 2, legs[i], dy + 12, Body);
            DrawEyes(eyes, eyeDir, dy + 2);
        }

        // İnişte ezilme
        void DrawSquash()
        {
            Box(-1, 4, 18, 10, Body);
            Box(-5, 8, 4, 4, Body);
            Box(17, 8, 4, 4, Body);
            foreach (int x in new[] { 1, 5, 9, 13 }) Box(x, 14, 2, 2, Body);
            DrawEyes(Eyes.Closed, 0, 6);
        }

        // Çizgili kubbe: cx ortası, bottom alt satırı
        void DrawDome(int cx, int bottom, int width, int height, int cutLeft)
        {
            for (int r = 0; r < height; r++)
            {
                double k = (height - r - 0.5) / height;
                int hw = Math.Max(1, (int)Math.Round(width / 2.0 * Math.Sqrt(1 - k * k)));
                int y = bottom - height + r, runStart = -hw, runGore = -1;
                for (int x = -hw; x <= hw; x++)
                {
                    int gore = x == hw ? -2 : Math.Min(4, (int)((x + 0.5 + hw) / (2.0 * hw) * 5));
                    if (gore == runGore) continue;
                    if (runGore >= 0) Box(cx + runStart, y, x - runStart, 1, runGore % 2 == 0 ? ChuteRed : ChuteCream);
                    runStart = x; runGore = gore;
                }
            }
        }

        void DrawChute(int sway, double ft)
        {
            int w, h, gap;
            if (ft < 0.10) return;
            if (ft < 0.24) { w = 10; h = 7; gap = 11; }
            else if (ft < 0.38) { w = 20; h = 9; gap = 11; }
            else if (ft < 0.56) { w = 38; h = 12; gap = 11; }
            else { w = 36; h = 12; gap = 11; }
            int cx = 8 + sway, bottom = -4 - gap;
            int o = w / 2 - 1, n = Math.Max(1, w / 6);
            Line(cx - o, bottom, -3, -5, Rope); Line(cx - n, bottom, -1, -5, Rope);
            Line(cx + o - 1, bottom, 18, -5, Rope); Line(cx + n - 1, bottom, 16, -5, Rope);
            DrawDome(cx, bottom, w, h, 0);
        }

        void DrawPacks(int dy)
        {
            foreach (int x in new[] { -5, 17 })
            {
                int edge = x < 0 ? x : x + 3;
                Box(x, dy - 2, 4, 1, ChuteRed);
                Box(x, dy - 1, 4, 11, Metal);
                Box(edge, dy - 1, 1, 11, MetalDark);
            }
        }

        void DrawFlames(int dy, bool strong, int f)
        {
            foreach (int x in new[] { -5, 17 })
            {
                bool flip = ((f + (x > 0 ? 1 : 0)) % 2) == 0;
                int len = strong ? 9 + f % 2 : 4 + f % 2;
                int core = flip ? x + 1 : x + 1;
                int side = flip ? core - 1 : core + 2;
                Box(core, dy + 10, 2, len, FlameYellow);
                Box(side, dy + 10, 1, strong ? 5 : 2, FlameOrange);
                Box(flip ? core + 1 : core, dy + 10 + len, 1, 2, FlameOrange);
            }
        }

        static readonly int[] Stand = { 4, 4, 4, 4 };
        static readonly int[] KickA = { 5, 3, 5, 3 }, KickB = { 3, 5, 3, 5 };
        static readonly int[] HangA = { 4, 3, 4, 3 }, HangB = { 3, 4, 3, 4 };
        static readonly int[] Short = { 3, 3, 3, 3 }, Tucked = { 2, 1, 1, 2 };

        public List<Cell> Draw()
        {
            outp = new List<Cell>();
            float u = Scale / 2f;

            // Duman arkada, dünyada sabit durur; küçülerek kaybolur
            foreach (Part p in parts)
            {
                double a = (now - p.Born) / p.Life;
                float size = a < 0.5 ? p.Size : a < 0.78 ? p.Size * 0.66f : p.Size * 0.34f;
                int s = Math.Max(1, (int)Math.Round(size * u));
                outp.Add(new Cell { R = new Rectangle((int)Math.Round(p.X) - s / 2, (int)Math.Round(p.Y) - s / 2, s, s), C = Smoke });
            }

            Point bp = BoxPos;
            ox = bp.X + 2 * Scale;
            oy = bp.Y + TopRows * Scale;
            lean = 0; pivot = 0;

            if (State == Mode.Returning) DrawReturn(now - flightStart);
            else if (State == Mode.Dragging)
            {
                double t = now - dragStart;
                bool up = ((int)(t / 0.2)) % 2 == 1;
                lean = Clamp(dragVx / (90.0 * Scale), -1.6, 1.6); pivot = 2;
                DrawBody(0, up, up, ((int)(t / 0.13)) % 2 == 0 ? KickA : KickB, Eyes.Wide, 0);
            }
            else if (State == Mode.Sleeping)
            {
                DrawBody(0, false, false, Stand, Eyes.Closed, 0);
                DrawZ((now - sleepStart) / 2.6, 1);
                DrawZ((now - sleepStart) / 2.6 + 0.5, 1);
            }
            else DrawIdle();
            if (State != Mode.Idle) reopen = true;
            return outp;
        }

        void DrawIdle()
        {
            if (working)
            {   // sürüklenip geri döndüyse laptopu yeniden açar
                if (reopen && !closing) { openStart = now; workAnimEnd = now + OpenDur; }
                reopen = false;
                DrawWork();
                return;
            }
            reopen = false;
            int dy = 0;
            if (now < hopEnd) dy = -(int)Math.Round(3 * Math.Abs(Math.Sin((now - hopStart) / 0.26 * Math.PI)));
            bool right = false, left = false, happy = false;
            if (now < waveEnd)
            {
                if (waveBoth) { right = left = true; happy = true; }
                else right = ((int)((waveEnd - now) / 0.16)) % 2 == 0;
            }
            Eyes e = happy ? Eyes.Happy : now < blinkEnd ? Eyes.Closed : Eyes.Normal;
            DrawBody(dy, left, right, Stand, e, happy ? 0 : now < lookEnd ? lookDir : CursorDir);
        }

        void DrawReturn(double ft)
        {
            double land = ft - LandTime;
            if (land < 0 && chute)
            {
                // Sarkaç gibi sallanır: kubbe bir yana, bacaklar öbür yana
                double grow = Clamp((ft - 0.4) / 0.6, 0, 1);
                double swing = Math.Sin((ft - 0.4) / 2.6 * 2 * Math.PI) * grow;
                lean = -swing * 0.75; pivot = 0;
                int sway = (int)Math.Round(-swing * 1.6);
                double keep = lean; lean = 0;
                DrawChute(sway, ft);
                lean = keep;
                DrawBody(0, true, true, ((int)(ft / 0.35)) % 2 == 0 ? HangA : HangB, ft < 0.8 ? Eyes.Wide : Eyes.Happy, 0);
            }
            else if (land < 0)
            {
                if (ft < JetHold) { DrawBody(0, false, false, KickA, Eyes.Wide, 0); return; }
                double vx = (PathAt(ft).X - PathAt(Math.Max(0, ft - 0.04)).X) / 0.04;
                lean = Clamp(vx / (60.0 * Scale), -1, 1) * 1.3; pivot = 7;
                bool ignite = ft < JetHold + JetIgnite;
                int f = (int)(ft / 0.07);
                DrawPacks(0);
                DrawFlames(0, LongFlame(ft), f);
                DrawBody(0, false, false, ignite ? Tucked : Short, ignite ? Eyes.Wide : Eyes.Normal, 0);
            }
            else if (chute)
            {
                if (land < 0.10) { DrawSquash(); DrawDome(8, -6, 36, 9, 0); }
                else if (land < 0.42)
                {   // kubbe kafasına düşer, altından bakar
                    DrawBody(0, false, false, Stand, Eyes.Wide, 0);
                    DrawDome(8, 1, 28, 8, 0);
                }
                else
                {
                    double c = land - 0.42;
                    if (c < 0.09) DrawDome(-5, 4, 22, 6, 0);       // arkasından sola kayar
                    else if (c < 0.18) DrawDome(-8, 11, 26, 5, 0);
                    else if (c < 0.46) DrawDome(-11, 16, 32, 3, 0); // yere serilir
                    DrawCheer(c);
                }
            }
            else
            {
                if (land < 0.12) { DrawPacks(3); DrawSquash(); }
                else if (land < 0.28) { DrawSquash(); }
                else DrawCheer(land - 0.28);
            }
        }

        // Kollar havada, gözler gülüyor, küçük bir sıçrayış
        void DrawCheer(double c)
        {
            int dy = c < 0.42 ? -(int)Math.Round(3 * Math.Sin(Math.PI * c / 0.42)) : 0;
            DrawBody(dy, true, true, Stand, Eyes.Happy, 0);
        }

        // Laptopun arkasında oturmuş, yazıyor. Kapak arkası bize dönük.
        void DrawWork()
        {
            double k;          // kapak açıklığı 0..1
            int baseRows = 2;  // alt kasa görünen satır
            if (closing)
            {
                double c = now - closeStart;
                k = 1 - Smooth(c / 0.26);
                if (c > 0.30) baseRows = c > 0.35 ? 0 : 1;
            }
            else
            {
                double o = now - openStart;
                if (o < 0.12) { k = 0; baseRows = o < 0.06 ? 1 : 2; }
                else k = Smooth((o - 0.12) / 0.30);
            }
            bool open = !closing && k >= 1;
            bool typing = open && !thinking;
            bool waving = now < waveEnd;
            bool blink = now < blinkEnd;

            // Gövde
            Box(0, 0, 16, 12, Body);
            int f = (int)((now - openStart) / 0.12);
            bool tap = typing && !waving && (f * 37) % 13 > 1;   // ara ara durur
            bool lDown = tap && f % 2 == 0, rDown = tap && f % 2 == 1;
            if (typing && !waving) Solid(lDown ? -3 : -4, lDown ? 7 : 5, 4, 4, 0, Body);
            else Solid(-4, 4, 4, 4, 0, Body);
            if (waving)
            {
                bool up = ((int)((waveEnd - now) / 0.16)) % 2 == 0;
                Solid(16, up ? -4 : 4, 4, up ? 6 : 4, 0, Body);
            }
            else if (typing) Solid(rDown ? 15 : 16, rDown ? 7 : 5, 4, 4, 0, Body);
            else Solid(16, 4, 4, 4, 0, Body);
            int[] lx = { 0, 4, 10, 14 };
            foreach (int x in lx) Solid(x, 12, 2, 4, 0, Body);

            // Ekranın ışığı yüzüne vuruyor
            if (open) Box(1, 6, 14, 1, ((int)(now / 0.3)) % 3 == 0 ? GlowB : GlowA);

            // Gözler: yazarken ekrana (aşağı), düşünürken yukarı-yana
            int top = waving ? 2 : typing ? 3 : thinking && open ? 1 : 2;
            int dir = thinking && open && !waving ? thinkDir : 0;
            DrawEyes(blink ? Eyes.Closed : Eyes.Normal, dir, top);

            // Kapak (arkası)
            int h = (int)Math.Round(7 * k);
            if (h > 0)
            {
                int t0 = 14 - h;
                Box(-1, t0, 18, h, LidLight);
                Box(-1, t0, 18, 1, LidEdge);
                Box(-1, t0, 1, h, LidEdge);
                Box(16, t0, 1, h, LidEdge);
                if (h >= 5) Box(7, t0 + h / 2, 2, 2, Body);    // küçük logo
            }
            // Alt kasa
            if (baseRows == 2) { Box(-4, 14, 24, 1, BaseTop); Box(-4, 15, 24, 1, BaseDark); }
            else if (baseRows == 1) Box(-3, 15, 22, 1, BaseDark);

            // Düşünürken üç nokta
            if (thinking && open && !waving)
            {
                int n = 1 + ((int)((now - thinkStart) / 0.28)) % 3;
                for (int i = 0; i < n; i++) Box(4 + i * 3, -4, 2, 2, ZColor);
            }
        }

        static readonly string[] ZGlyph = { "####", "..#.", ".#..", "####" };
        void DrawZ(double phase, int big)
        {
            if (phase < 0) return;
            double f = phase - Math.Floor(phase);
            int y = (int)Math.Round(-1 - f * 13), x = 16 + (int)Math.Round(f * 6);
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    if (ZGlyph[r][c] == '#') Box(x + c, y + r, 1, 1, ZColor);
        }

        // ================= Resme dökme =================
        public static Rectangle Bounds(List<Cell> cells)
        {
            Rectangle b = cells[0].R;
            foreach (Cell c in cells) b = Rectangle.Union(b, c.R);
            return b;
        }

        public static void Paint(Graphics g, List<Cell> cells, int offX, int offY)
        {
            var brushes = new Dictionary<int, SolidBrush>();
            foreach (Cell c in cells)
            {
                SolidBrush b;
                if (!brushes.TryGetValue(c.C.ToArgb(), out b)) brushes[c.C.ToArgb()] = b = new SolidBrush(c.C);
                g.FillRectangle(b, c.R.X - offX, c.R.Y - offY, c.R.Width, c.R.Height);
            }
            foreach (SolidBrush b in brushes.Values) b.Dispose();
        }

        // Ekrana dokunmadan kare kare önizleme: ClaudePet.exe --render-test klasör
        public static void RenderTest(string dir)
        {
            RenderScene(dir + "\\test-parasut.png", 900, 60, 0.16, 5.2, false);
            RenderScene(dir + "\\test-jetpack.png", 700, 660, 0.16, 5.2, false);
            RenderScene(dir + "\\test-surukle.png", 700, 600, 0.10, 1.6, true);
            RenderWork(dir + "\\test-calisma.png");
        }

        // 0.3 s'de iş başlar, 6.1 s'de izin bildirimi, 7.6 s'de biter
        static void RenderWork(string file)
        {
            var a = new PetAnimator(7);
            a.Scale = 6; a.Anchor = new Point(1300, 600); a.Pos = new PointF(1300, 600);
            a.Update(0.001);
            const int W = 200, H = 170, N = 10;
            double[] times = { 0.30, 0.36, 0.42, 0.50, 0.58, 0.66, 0.78, 1.0, 1.12, 1.24,
                               1.36, 1.48, 2.0, 3.2, 3.6, 4.0, 4.5, 4.7, 4.9, 5.2,
                               6.0, 7.0, 7.6, 7.70, 7.80, 7.90, 8.00, 8.10, 8.3, 8.6 };
            int rows = (times.Length + N - 1) / N;
            bool started = false, waved = false, stopped = false;
            using (var sheet = new Bitmap(W * N, H * rows, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(sheet))
            using (var font = new Font("Consolas", 9))
            {
                g.Clear(Color.FromArgb(24, 24, 24));
                double t = 0.001;
                for (int k = 0; k < times.Length; k++)
                {
                    while (t < times[k])
                    {
                        t += 0.016;
                        a.Update(t);
                        if (!started && t >= 0.30) { a.StartWork(); started = true; }
                        if (!waved && t >= 6.1) { a.Wave(false, 1.5); waved = true; }
                        if (!stopped && t >= 7.6) { a.StopWork(true); stopped = true; }
                    }
                    int cx = (k % N) * W, cy = (k / N) * H;
                    g.SetClip(new Rectangle(cx, cy, W - 1, H - 1));
                    g.Clear(Color.FromArgb(34, 34, 34));
                    Paint(g, a.Draw(), a.BoxPos.X - cx - (W - 72) / 2, a.BoxPos.Y - cy - 40);
                    g.DrawString(string.Format("{0:0.00}{1}", t, a.thinking ? " dus" : ""), font, Brushes.Yellow, cx + 3, cy + 3);
                    g.ResetClip();
                }
                sheet.Save(file, ImageFormat.Png);
            }
        }

        static void RenderScene(string file, int x, int y, double step, double dur, bool drag)
        {
            var a = new PetAnimator(5);
            a.Scale = 6; a.Anchor = new Point(1300, 600); a.Pos = new PointF(x, y);
            a.Update(0.001);
            if (drag) a.StartDrag(); else a.StartReturn();
            const int W = 250, H = 250, N = 8;
            int n = (int)(dur / step), rows = (n + N - 1) / N;
            using (var sheet = new Bitmap(W * N, H * rows, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(sheet))
            using (var font = new Font("Consolas", 9))
            {
                g.Clear(Color.FromArgb(24, 24, 24));
                int k = 0; double t = 0.001;
                for (double stop = step; k < n; stop += step, k++)
                {
                    while (t < stop)
                    {
                        t += 0.016;
                        if (drag) a.Pos = new PointF(x + (float)Math.Sin(t * 4) * 250, y);
                        a.Update(t);
                    }
                    int cx = (k % N) * W, cy = (k / N) * H;
                    g.SetClip(new Rectangle(cx, cy, W - 1, H - 1));
                    g.Clear(Color.FromArgb(34, 34, 34));
                    List<Cell> cells = a.Draw();
                    Paint(g, cells, a.BoxPos.X + 36 - cx - W / 2, a.BoxPos.Y + 33 - cy - 130);
                    g.DrawString(string.Format("{0:0.00}  {1},{2}", t, a.BoxPos.X, a.BoxPos.Y), font, Brushes.Yellow, cx + 3, cy + 3);
                    g.ResetClip();
                }
                sheet.Save(file, ImageFormat.Png);
            }
        }
    }
}
