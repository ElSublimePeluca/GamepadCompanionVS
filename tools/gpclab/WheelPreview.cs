using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Cairo;
// Cairo tambien define un tipo Path; en este archivo Path siempre es el de System.IO.
using Path = System.IO.Path;
using GamepadCompanion.Gui;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace GamepadCompanion.Lab;

// `gpclab wheel [salida.png] [--scale=N]`: la rueda vieja y la nueva lado a lado,
// con labels de verdad. La nueva la dibuja WheelPainter.Draw, el mismo método que
// llama RadialMenuDialog en el juego; la vieja se reconstruye con las mismas
// llamadas del engine que hacía su composer (el texto con
// AutobreakAndDrawMultilineTextAt, que es lo que corre GuiElementStaticText), así
// que el encimado que se ve es el que se veía en el juego.
internal static class WheelPreview
{
    // Una rueda cargada con nombres reales: los defaults del mod y hotkeys de
    // vanilla en es-419, que son de los más largos que hay (ver el comando).
    private static readonly string?[] Crowded =
    {
        "Personaje",
        "Chat",
        "Manual",
        "Mostrar/Ocultar informacion de bloques y entidades",
        "Intercambiar contenidos de la mano izquierda/derecha",
        "Seleccionar Modo Herramienta / Modo de Formación de Arcilla",
        "Tecla F",
        "Personaje + Manual + Chat",
        "Mantener Alt",
        null,
        "Teclado virtual",
        "Configurar",
    };

    private static readonly string?[] Defaults =
    {
        "Personaje", "Chat", "Manual", null, null, null, null, null, null, null,
        "Teclado virtual", "Configurar",
    };

    // El usuario del reporte de Komet juega en ruso: el cirílico es más ancho.
    private static readonly string?[] Russian =
    {
        "Персонаж", "Чат", "Справочник",
        "Показать/скрыть информацию о блоках и сущностях",
        "Поменять местами содержимое левой/правой руки",
        null, "Клавиша F", null, null, null,
        "Виртуальная клавиатура", "Настроить",
    };

    public static int Run(string gameRoot, string[] args)
    {
        string output = args.FirstOrDefault(a => !a.StartsWith('-'))
                     ?? Path.Combine(Path.GetTempPath(), "gpclab-wheel.png");
        float scale = 1f;
        if (args.FirstOrDefault(a => a.StartsWith("--scale=", StringComparison.Ordinal)) is string sc)
            scale = float.Parse(sc["--scale=".Length..], CultureInfo.InvariantCulture);
        RuntimeEnv.GUIScale = scale;

        var text = new TextDrawUtil();
        using SurfacePattern grain = Grain(gameRoot, scale);

        var panels = new (string Title, Action<Context, double, double> Draw)[]
        {
            ("antes (1.17.2): slot 3 resaltado", (ctx, cx, cy) => DrawOld(ctx, text, cx, cy, Crowded, 3, grain)),
            ("ahora: el mismo slot 3",            (ctx, cx, cy) => WheelPainter.Draw(ctx, text, cx, cy, Crowded, 3, grain, false)),
            ("ahora: los defaults, nada resaltado", (ctx, cx, cy) => WheelPainter.Draw(ctx, text, cx, cy, Defaults, -1, grain, false)),
            ("ahora: ruso, slot 10 resaltado",     (ctx, cx, cy) => WheelPainter.Draw(ctx, text, cx, cy, Russian, 10, grain, false)),
        };

        double side = GuiElement.scaled(WheelPainter.Size) + 24;
        double titleH = 26;
        int cols = 2, rows = (panels.Length + cols - 1) / cols;
        int width = (int)(cols * side), height = (int)(rows * (side + titleH));
        using var surface = new ImageSurface(Format.Argb32, width, height);
        using var ctx = new Context(surface);

        var titleFont = CairoFont.WhiteSmallText();
        titleFont.UnscaledFontsize = 15;
        for (int p = 0; p < panels.Length; p++)
        {
            double x0 = (p % cols) * side, y0 = (p / cols) * (side + titleH);
            ctx.Save();
            ctx.Rectangle(x0, y0, side, side + titleH);
            ctx.Clip();
            Backdrop(ctx, x0, y0 + titleH, side, side);
            ctx.SetSourceRGBA(0.1, 0.1, 0.1, 1);
            ctx.Rectangle(x0, y0, side, titleH);
            ctx.Fill();
            titleFont.SetupContext(ctx);
            // El título sin escalar: es del harness, no de la rueda.
            float keep = RuntimeEnv.GUIScale;
            RuntimeEnv.GUIScale = 1f;
            titleFont.SetupContext(ctx);
            text.DrawTextLine(ctx, titleFont, panels[p].Title, x0 + 8, y0 + 4);
            RuntimeEnv.GUIScale = keep;
            panels[p].Draw(ctx, x0 + side / 2, y0 + titleH + side / 2);
            ctx.Restore();
        }
        surface.WriteToPng(output);
        Console.WriteLine($"  escrito: {output}  (GUIScale {scale})");

        // Lo que cuesta acomodar los 12 labels, que es lo que paga cada
        // recomposición (o sea, cada vez que el stick cambia de slot).
        // La primera vez que se abre la rueda no hay nada guardado: eso es lo que
        // se mide, sin la memoria de WheelPainter.
        var sw = new Stopwatch();
        const int rounds = 10;
        for (int r = 0; r < rounds; r++)
        {
            WheelPainter.ForgetLayouts();
            sw.Start();
            for (int i = 0; i < Crowded.Length; i++)
                if (Crowded[i] is string label)
                    WheelPainter.FitSector(label, i, Crowded.Length, WheelPainter.LabelFont(false), false);
            WheelPainter.FitHub(Crowded[3]!, WheelPainter.HubFont(), false);
            sw.Stop();
        }
        Console.WriteLine($"  acomodar 12 labels + el centro, sin memoria: {sw.Elapsed.TotalMilliseconds / rounds:0.00} ms");
        if (args.Contains("--profile"))
        {
            for (int i = 0; i < Crowded.Length; i++)
            {
                if (Crowded[i] is not string label) continue;
                var one = Stopwatch.StartNew();
                for (int r = 0; r < rounds; r++)
                {
                    WheelPainter.ForgetLayouts();
                    WheelPainter.FitSector(label, i, Crowded.Length, WheelPainter.LabelFont(false), false);
                }
                Console.WriteLine($"    slot {i,2}: {one.Elapsed.TotalMilliseconds / rounds:0.00} ms  {label}");
            }
            var font = WheelPainter.LabelFont(false);
            var m = Stopwatch.StartNew();
            for (int r = 0; r < 1000; r++) font.GetTextExtents("Intercambiar contenidos " + (r % 50));
            Console.WriteLine($"    una medición de Cairo: {m.Elapsed.TotalMilliseconds / 1000 * 1000:0.0} µs");
            var e = Stopwatch.StartNew();
            for (int r = 0; r < 1000; r++) font.GetFontExtents();
            Console.WriteLine($"    GetFontExtents: {e.Elapsed.TotalMilliseconds / 1000 * 1000:0.0} µs");
        }

        // Cuánto ancho le da cada sector a una, dos y tres líneas (la mejor altura
        // para la línea más angosta). Los demás slots son espejos de estos.
        double lineH = WheelPainter.LabelFont(false).GetFontExtents().Height;
        for (int slot = 0; slot <= Crowded.Length / 4; slot++)
        {
            var sector = WheelPainter.SectorFor(slot, Crowded.Length);
            var row = new System.Collections.Generic.List<string>();
            for (int lines = 1; lines <= WheelPainter.MaxLines; lines++)
            {
                double best = 0;
                for (double y = -sector.R2; y <= sector.R2; y += 1)
                    if (sector.LineWidths(y, lines, lineH, out double[] w))
                        best = Math.Max(best, w.Min());
                row.Add($"{lines} línea(s): {best,5:0} px");
            }
            Console.WriteLine($"  slot {slot,2}: " + string.Join("   ", row));
        }
        foreach (string word in new[] { "Configurar", "Personaje", "Virtual keyboard", "Справочник", "Intercambiar" })
            Console.WriteLine($"  \"{word}\": {WheelPainter.LabelFont(false).GetTextExtents(word).Width:0} px");
        return 0;
    }

    // La rueda de hasta 1.17.2, con las mismas cuentas que su Compose: 12 cajas
    // de 96×30 a 170 px del centro sobre un AddShadedDialogBG de 440×440.
    private static void DrawOld(Context ctx, TextDrawUtil text, double cx, double cy,
                                string?[] labels, int highlighted, SurfacePattern grain)
    {
        double size = GuiElement.scaled(440), x0 = cx - size / 2, y0 = cy - size / 2;

        // GuiElementDialogBackground.ComposeElements con Shade, sin el blur.
        GuiElement.RoundRectangle(ctx, x0, y0, size, size - 1, GuiStyle.DialogBGRadius);
        ctx.SetSourceRGBA(GuiStyle.DialogStrongBgColor);
        ctx.FillPreserve();
        ctx.SetSourceRGBA(GuiStyle.DialogLightBgColor[0] * 2.1, GuiStyle.DialogStrongBgColor[1] * 2.1,
                          GuiStyle.DialogStrongBgColor[2] * 2.1, 1.0);
        ctx.LineWidth = 10;
        ctx.StrokePreserve();
        ctx.SetSource(grain);
        ctx.FillPreserve();
        ctx.SetSourceRGBA(0.17647058823529413, 7.0 / 51.0, 11.0 / 85.0, 0.55 * 0.55);
        ctx.LineWidth = 5;
        ctx.Stroke();

        for (int i = 0; i < labels.Length; i++)
        {
            double angle = -Math.PI / 2 + i * (Math.PI * 2 / labels.Length);
            double sx = GuiElement.scaled(220 + 170 * Math.Cos(angle) - 48);
            double sy = GuiElement.scaled(220 + 170 * Math.Sin(angle) - 15);
            var font = CairoFont.WhiteSmallishText();
            font.Color = i == highlighted ? new[] { 1.00, 0.84, 0.20, 1.00 }
                                          : new[] { 0.75, 0.75, 0.75, 0.85 };
            font.WithWeight(FontWeight.Bold);
            font.WithStroke(new[] { 0.0, 0.0, 0.0, 0.9 }, 2.0);
            font.SetupContext(ctx);
            text.AutobreakAndDrawMultilineTextAt(ctx, font, labels[i] ?? "—", (int)(x0 + sx),
                                                 (int)(y0 + sy), GuiElement.scaled(96),
                                                 EnumTextOrientation.Center);
        }
    }

    // El patrón que le pone el juego a sus diálogos, armado igual que
    // GuiElement.getPattern(capi, dirtTextureName, true, 64, 0.125f) pero leyendo
    // el PNG del disco, porque acá no hay AssetManager.
    private static SurfacePattern Grain(string gameRoot, float scale)
    {
        string png = Path.Combine(gameRoot, "assets", "game", "textures", "gui", "backgrounds", "soil.png");
        var bitmap = new BitmapExternal(png);
        bitmap.MulAlpha(64);
        using ImageSurface image = GuiElement.getImageSurfaceFromAsset(bitmap);
        var pattern = new SurfacePattern(image)
        {
            Extend = Extend.Repeat,
            Filter = Filter.Nearest,
        };
        var matrix = new Matrix();
        matrix.Scale(0.125 / scale, 0.125 / scale);
        pattern.Matrix = matrix;
        bitmap.Dispose();
        return pattern;
    }

    // Un mundo de mentira detrás: cielo de día arriba y tierra con bloques abajo,
    // para ver la transparencia sobre algo claro y algo con detalle.
    private static void Backdrop(Context ctx, double x, double y, double w, double h)
    {
        using (var sky = new LinearGradient(0, y, 0, y + h * 0.55))
        {
            sky.AddColorStop(0, new Color(0.45, 0.66, 0.90, 1));
            sky.AddColorStop(1, new Color(0.80, 0.87, 0.93, 1));
            ctx.SetSource(sky);
            ctx.Rectangle(x, y, w, h * 0.55);
            ctx.Fill();
        }
        var rng = new Random(7);
        double block = 32;
        for (double by = y + h * 0.55; by < y + h; by += block)
            for (double bx = x; bx < x + w; bx += block)
            {
                double t = rng.NextDouble() * 0.12;
                bool grass = by < y + h * 0.55 + block;
                if (grass) ctx.SetSourceRGBA(0.33 + t, 0.52 + t, 0.22 + t, 1);
                else ctx.SetSourceRGBA(0.42 + t, 0.31 + t, 0.22 + t, 1);
                ctx.Rectangle(bx, by, block, block);
                ctx.Fill();
            }
    }
}
