using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// 生成 Codex 账号切换的多尺寸图标
public static class IconGen
{
    public static void Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(outDir);
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var bitmaps = new System.Collections.Generic.List<Bitmap>();
        foreach (int s in sizes) bitmaps.Add(Draw(s));
        // 保存 PNG 预览
        bitmaps[bitmaps.Count - 1].Save(Path.Combine(outDir, "icon256.png"), ImageFormat.Png);
        // 写 ICO（PNG 压缩条目，Vista+ 支持）
        using (var fs = new FileStream(Path.Combine(outDir, "app.ico"), FileMode.Create))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((ushort)0); // reserved
            bw.Write((ushort)1); // type icon
            bw.Write((ushort)bitmaps.Count);
            var pngData = new System.Collections.Generic.List<byte[]>();
            foreach (var b in bitmaps)
            {
                using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngData.Add(ms.ToArray()); }
            }
            int offset = 6 + 16 * bitmaps.Count;
            for (int i = 0; i < bitmaps.Count; i++)
            {
                int s = sizes[i];
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)0);          // colors
                bw.Write((byte)0);          // reserved
                bw.Write((ushort)1);        // planes
                bw.Write((ushort)32);       // bpp
                bw.Write((uint)pngData[i].Length);
                bw.Write((uint)offset);
                offset += pngData[i].Length;
            }
            foreach (var d in pngData) bw.Write(d);
        }
        foreach (var b in bitmaps) b.Dispose();
        Console.WriteLine("icons written to " + outDir);
    }

    static Bitmap Draw(int s)
    {
        var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            float k = s / 256f; // 设计基准 256

            // 圆角方块底
            var rect = new RectangleF(8 * k, 8 * k, 240 * k, 240 * k);
            using (var path = RoundedRect(rect, 52 * k))
            {
                // 蓝色渐变（微软蓝 → 深蓝）
                using (var lg = new LinearGradientBrush(rect, Color.FromArgb(0, 132, 230), Color.FromArgb(0, 78, 168), 90f))
                    g.FillPath(lg, path);
                // 顶部高光（裁剪到圆角内）
                var state = g.Save();
                g.SetClip(path);
                using (var hl = new LinearGradientBrush(new RectangleF(8 * k, 8 * k, 240 * k, 120 * k), Color.FromArgb(60, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    g.FillRectangle(hl, 8 * k, 8 * k, 240 * k, 120 * k);
                g.Restore(state);
            }

            // 白色卡片（账号行）
            float cardX = 42 * k, cardY = 62 * k, cardW = 172 * k, cardH = 132 * k;
            var cardRect = new RectangleF(cardX, cardY, cardW, cardH);
            using (var shadow = RoundedRect(new RectangleF(cardX + 0, cardY + 6 * k, cardW, cardH), 22 * k))
            using (var sb = new SolidBrush(Color.FromArgb(45, 0, 30, 80)))
                g.FillPath(sb, shadow);
            using (var card = RoundedRect(cardRect, 22 * k))
            using (var cb = new SolidBrush(Color.White))
                g.FillPath(cb, card);

            // 卡片里的三行：头像点 + 文本线
            float pad = 20 * k;
            float rowH = (cardH - 2 * pad) / 3f;
            for (int i = 0; i < 3; i++)
            {
                float cy = cardY + pad + rowH * i + rowH / 2f;
                float dotR = 9 * k;
                using (var db = new SolidBrush(i == 0 ? Color.FromArgb(0, 120, 212) : Color.FromArgb(176, 186, 200)))
                    g.FillEllipse(db, cardX + pad - dotR, cy - dotR, dotR * 2, dotR * 2);
                float lineX = cardX + pad + dotR * 2 + 10 * k;
                float lineW = cardW - (lineX - cardX) - pad - (i == 0 ? 0 : 18 * k);
                using (var lb = new SolidBrush(i == 0 ? Color.FromArgb(46, 62, 82) : Color.FromArgb(188, 198, 212)))
                using (var lp = RoundedRect(new RectangleF(lineX, cy - 5 * k, lineW, 10 * k), 5 * k))
                    g.FillPath(lb, lp);
            }

            // 右下角切换徽标（两个箭头）
            float bx = 158 * k, by = 150 * k, bs = 74 * k;
            using (var badge = RoundedRect(new RectangleF(bx, by, bs, bs), 20 * k))
            using (var bb = new SolidBrush(Color.FromArgb(255, 178, 44)))
                g.FillPath(bb, badge);
            // 白色双箭头
            using (var pen = new Pen(Color.White, 7 * k))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, bx + 18 * k, by + 28 * k, bx + 56 * k, by + 28 * k);
                g.DrawLine(pen, bx + 46 * k, by + 18 * k, bx + 56 * k, by + 28 * k);
                g.DrawLine(pen, bx + 46 * k, by + 38 * k, bx + 56 * k, by + 28 * k);
                g.DrawLine(pen, bx + 56 * k, by + 48 * k, bx + 18 * k, by + 48 * k);
                g.DrawLine(pen, bx + 28 * k, by + 38 * k, bx + 18 * k, by + 48 * k);
                g.DrawLine(pen, bx + 28 * k, by + 58 * k, bx + 18 * k, by + 48 * k);
            }
        }
        return bmp;
    }

    static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

