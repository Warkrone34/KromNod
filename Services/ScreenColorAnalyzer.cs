namespace KromNod.Services;

/// <summary>
/// Küçültülmüş ekran karesinden (BGRA) bölge başına LED rengi çıkarır. Düz ortalama griye kaydığı için
/// baskın renk tonu seçilir; siyah film bantları ve karanlık pikseller renge katılmaz.
/// Dönen değerler doğrusal LED (PWM) düzeyidir, 0..255.
/// </summary>
public sealed class ScreenColorAnalyzer
{
    public static readonly string[] Zones = { "full", "left", "right", "top", "bottom" };

    private const int Bins = 24;
    private const double EdgeShare = 0.33;
    private const double MaxBarShare = 0.25;
    private const int BarThreshold = 16;
    // RGB LED'in "beyazı" maviye kaçar; beyaz ve karışık tonlar doğru görünsün diye dengelenir.
    private const double WhiteR = 1.0, WhiteG = 0.85, WhiteB = 0.65;

    private static readonly double[] ToLinear = BuildLinearLut();

    private sealed class Acc
    {
        public readonly double[] W = new double[Bins], R = new double[Bins], G = new double[Bins], B = new double[Bins];
        public double SumR, SumG, SumB, SumV2, Neutral;
        public double N;
        public int LastBin = -1;

        public void Reset()
        {
            Array.Clear(W); Array.Clear(R); Array.Clear(G); Array.Clear(B);
            SumR = SumG = SumB = SumV2 = Neutral = 0;
            N = 0;
        }
    }

    private readonly Acc[] _acc = Zones.Select(_ => new Acc()).ToArray();

    private static double[] BuildLinearLut()
    {
        var lut = new double[256];
        for (int i = 0; i < 256; i++) lut[i] = Linear(i);
        return lut;
    }

    /// <summary>
    /// Arayüzdeki sRGB rengi LED'e çevirir. LED doğrusal çalıştığı için ham sRGB değerler soluk görünür
    /// (turuncu sarıya kayar); kanal oranı doğrusallaştırılır, en parlak kanal aynı bırakılır.
    /// </summary>
    public static (double R, double G, double B) SrgbToLed(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b));
        if (max <= 0) return (0, 0, 0);
        double lr = Linear(r) * WhiteR, lg = Linear(g) * WhiteG, lb = Linear(b) * WhiteB;
        double k = max / Math.Max(lr, Math.Max(lg, lb));
        return (lr * k, lg * k, lb * k);
    }

    public static double LedToSrgb(double v)
    {
        double c = Math.Clamp(v, 0, 255) / 255.0;
        return 255 * (c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055);
    }

    private static double Linear(double v)
    {
        double c = Math.Clamp(v, 0, 255) / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    /// <param name="rotation">DXGI_MODE_ROTATION: 0/1 = yok, 2 = 90°, 3 = 180°, 4 = 270°.</param>
    public (double R, double G, double B)[] Analyze(ReadOnlySpan<byte> bgra, int width, int height, int stride, int rotation = 1)
    {
        foreach (var a in _acc) a.Reset();
        var (x0, x1, y0, y1) = FindContent(bgra, width, height, stride);

        for (int y = y0; y < y1; y++)
        {
            var row = bgra.Slice(y * stride, width * 4);
            double v = (y - y0 + 0.5) / (y1 - y0);
            for (int x = x0; x < x1; x++)
            {
                double u = (x - x0 + 0.5) / (x1 - x0);
                var (du, dv) = rotation switch
                {
                    2 => (1 - v, u),
                    3 => (1 - u, 1 - v),
                    4 => (v, 1 - u),
                    _ => (u, v)
                };

                int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                double val = max / 255.0;
                double sat = max == 0 ? 0 : (max - min) / (double)max;
                double weight = sat * sat * val;
                int bin = HueBin(r, g, b, max, min);

                // Kenar bölgelerinde kenara yakın piksel daha ağır basar; ışık kendi köşesindeki rengi gösterir.
                Add(_acc[0], 1);
                Add(_acc[1], 1 - du / EdgeShare);
                Add(_acc[2], 1 - (1 - du) / EdgeShare);
                Add(_acc[3], 1 - dv / EdgeShare);
                Add(_acc[4], 1 - (1 - dv) / EdgeShare);

                void Add(Acc a, double edge)
                {
                    if (edge <= 0) return;
                    double lr = ToLinear[r], lg = ToLinear[g], lb = ToLinear[b];
                    double w = weight * edge;
                    a.N += edge;
                    a.SumR += lr * edge; a.SumG += lg * edge; a.SumB += lb * edge;
                    a.SumV2 += val * val * edge;
                    a.Neutral += (1 - sat) * val * edge;
                    a.W[bin] += w;
                    a.R[bin] += lr * w; a.G[bin] += lg * w; a.B[bin] += lb * w;
                }
            }
        }

        return Array.ConvertAll(_acc, Resolve);
    }

    private static (double R, double G, double B) Resolve(Acc a)
    {
        if (a.N == 0) return (0, 0, 0);

        // Ton geçişlerinde iki renk arasında gidip gelmesin diye önceki baskın tona küçük öncelik verilir.
        int best = 0;
        double bestScore = -1;
        for (int i = 0; i < Bins; i++)
        {
            double score = WindowSum(a.W, i);
            if (a.LastBin >= 0 && CircularDistance(i, a.LastBin) <= 1) score *= 1.2;
            if (score > bestScore) { bestScore = score; best = i; }
        }
        double domW = WindowSum(a.W, best);
        a.LastBin = domW > 1e-6 ? best : -1;

        var mean = Normalize(a.SumR, a.SumG, a.SumB);
        var dom = domW > 1e-6 ? Normalize(WindowSum(a.R, best), WindowSum(a.G, best), WindowSum(a.B, best)) : mean;
        // Belirgin bir renk varsa neredeyse saf verilir (başka renkler karışıp pembeye/griye kaydırmasın);
        // yalnızca gerçekten renksiz sahnede ortalamaya dönülür.
        double share = Math.Clamp(domW / (domW + a.Neutral * 0.35 + 1e-9) * 2.2, 0, 1);
        double purity = 1 + 0.5 * share;
        double Mix(double m, double d) => Math.Pow(m + (d - m) * share, purity);
        double r = Mix(mean.R, dom.R) * WhiteR, g = Mix(mean.G, dom.G) * WhiteG, b = Mix(mean.B, dom.B) * WhiteB;

        // Parlaklık sahneye göre oynamaz, kullanıcının ayarında sabit kalır; yalnızca siyah ekranda söner.
        // Toplam ışığa göre ölçekleme, üç kanalı yanan beyazın tek renkten parlak görünmesini önler.
        double level = Math.Clamp((Math.Sqrt(a.SumV2 / a.N) - 0.015) / 0.06, 0, 1);
        double max = Math.Max(r, Math.Max(g, b));
        if (level <= 0 || max <= 1e-9) return (0, 0, 0);
        double k = level * 255 / max / Math.Sqrt((r + g + b) / max);
        return (r * k, g * k, b * k);
    }

    /// <summary>Kenarlardaki siyah film bantlarını (her kenarda en çok %25) dışarıda bırakır.</summary>
    private static (int X0, int X1, int Y0, int Y1) FindContent(ReadOnlySpan<byte> px, int w, int h, int stride)
    {
        int maxX = (int)(w * MaxBarShare), maxY = (int)(h * MaxBarShare);
        int y0 = 0, y1 = h, x0 = 0, x1 = w;
        while (y0 < maxY && IsDark(px, 0, w, y0, y0 + 1, stride)) y0++;
        while (h - y1 < maxY && IsDark(px, 0, w, y1 - 1, y1, stride)) y1--;
        while (x0 < maxX && IsDark(px, x0, x0 + 1, y0, y1, stride)) x0++;
        while (w - x1 < maxX && IsDark(px, x1 - 1, x1, y0, y1, stride)) x1--;
        return (x0, x1, y0, y1);
    }

    private static bool IsDark(ReadOnlySpan<byte> px, int x0, int x1, int y0, int y1, int stride)
    {
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int o = y * stride + x * 4;
                if (px[o] > BarThreshold || px[o + 1] > BarThreshold || px[o + 2] > BarThreshold) return false;
            }
        return true;
    }

    private static int HueBin(int r, int g, int b, int max, int min)
    {
        double d = max - min;
        if (d == 0) return 0;
        double h = max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d;
        return (int)Math.Floor((h + 6) % 6 / 6 * Bins) % Bins;
    }

    private static double WindowSum(double[] v, int center)
    {
        double s = 0;
        for (int i = -2; i <= 2; i++) s += v[(center + i + Bins) % Bins];
        return s;
    }

    private static int CircularDistance(int a, int b)
    {
        int d = Math.Abs(a - b);
        return Math.Min(d, Bins - d);
    }

    private static (double R, double G, double B) Normalize(double r, double g, double b)
    {
        double m = Math.Max(r, Math.Max(g, b));
        return m <= 1e-9 ? (0, 0, 0) : (r / m, g / m, b / m);
    }
}
