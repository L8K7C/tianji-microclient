using System.Drawing;

namespace Tianji.UI;

/// <summary>启动器雪花层：仅绘制粒子，不依赖视频解码或外部壁纸软件。</summary>
internal static class LauncherSnow
{
    private readonly record struct Flake(float X, float Y, float Radius, float Speed,
        float Drift, float Sway, float Phase, int Alpha);

    private static readonly Flake[] Flakes = CreateFlakes();

    private static Flake[] CreateFlakes()
    {
        var random = new Random(3716003);
        var flakes = new Flake[76];
        for (int i = 0; i < flakes.Length; i++)
        {
            float depth = (float)random.NextDouble();
            flakes[i] = new Flake((float)random.NextDouble(), (float)random.NextDouble(),
                0.65f + depth * 1.65f, 16f + depth * 46f,
                2f + depth * 8f, 5f + (float)random.NextDouble() * 15f,
                (float)random.NextDouble() * MathF.Tau, 85 + (int)(depth * 145));
        }
        return flakes;
    }

    public static void Paint(Graphics g, float width, float height, double seconds)
    {
        if (width <= 0 || height <= 0 || !double.IsFinite(seconds)) return;
        seconds = Math.Max(0, seconds);
        using var brush = new SolidBrush(Color.White);
        foreach (var flake in Flakes)
        {
            double x = flake.X * width + seconds * flake.Drift
                + Math.Sin(seconds * 0.42 + flake.Phase) * flake.Sway;
            double y = flake.Y * height + seconds * flake.Speed;
            float px = (float)(x % (width + 12)) - 6;
            float py = (float)(y % (height + 12)) - 6;
            float r = flake.Radius;
            brush.Color = Color.FromArgb(flake.Alpha, Color.White);
            g.FillEllipse(brush, px - r, py - r, r * 2, r * 2);
        }
    }
}
