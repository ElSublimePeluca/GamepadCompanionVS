using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace GamepadCompanion.Gui;

// Cómo se ve la rueda: un anillo de sectores, uno por slot, con el label
// adentro, y en el centro el label ENTERO del slot resaltado.
//
// Hasta 1.17 cada slot era un AddStaticText de 96×30 sobre un cuadrado
// marrón. GuiElementStaticText parte el texto al ancho de su caja pero lo
// dibuja más allá de su alto, así que un label largo (los nombres de las
// hotkeys de vanilla llegan a 65 caracteres en pt-br, y los de otros mods
// no tienen techo) se apilaba en 3 o 4 líneas encima del slot de abajo. Y
// una palabra más ancha que la caja se partía al medio: "Configur" + "ar".
// Acá cada label tiene su región — su sector, descontando un margen — y
// nunca sale de ella: si no entra en MaxLines líneas, la última termina en
// "...". Lo que se corta se lee completo en el centro al resaltar el slot.
//
// Estática, sin capi y sin estado del diálogo, como GlyphArt: gpclab llama a
// estos mismos métodos para dibujar la rueda sin abrir el juego (comando
// `wheel`), y también para probar que ningún label se sale de su sector.
//
// Ángulos: en radianes, medidos en sentido horario desde arriba, que es como
// numera los slots RadialMenuDialog.ComputeSlot (slot 0 a las 12). Cairo mide
// desde +x, también en sentido horario porque la y crece hacia abajo, así que
// el ángulo de Cairo es el nuestro menos π/2.
internal static class WheelPainter
{
    // ── geometría, en unidades sin escalar ──────────────────────────────────
    internal const double OuterRadius = 236;
    internal const double InnerRadius = 90;
    internal const double HubRadius   = 82;
    // Separación entre sectores. Constante a lo largo del radio (los bordes son
    // paralelos a la bisectriz del hueco), no un ángulo: con un ángulo el hueco
    // sería un hilo junto al centro y una zanja en el borde.
    private const double Gap       = 3;
    // Cuánto sobresale el sector resaltado.
    private const double Pop       = 6;
    // Del texto al borde visible de su sector.
    private const double TextInset = 4;
    private const double Margin    = Pop + 7;

    // Lado del cuadrado que ocupa la rueda entera, para el ElementBounds.
    internal const double Size = 2 * (OuterRadius + Margin);

    internal const int MaxLines    = 3;
    internal const int HubMaxLines = 5;

    // ── colores ─────────────────────────────────────────────────────────────
    // Los del juego (GuiStyle) donde existen, para que la rueda sea de la misma
    // familia que el inventario y el manual.
    private static readonly double[] SectorFill = { 0x40 / 255.0, 0x35 / 255.0, 0x29 / 255.0 }; // DialogStrongBgColor
    private static readonly double[] EmptyFill  = { 0x2e / 255.0, 0x26 / 255.0, 0x1e / 255.0 };
    private static readonly double[] HubFill    = { 0x2a / 255.0, 0x21 / 255.0, 0x1b / 255.0 };
    private static readonly double[] Plate      = { 0x14 / 255.0, 0x10 / 255.0, 0x0c / 255.0 };
    private static readonly double[] LitInner   = { 0x5c / 255.0, 0x47 / 255.0, 0x30 / 255.0 };
    private static readonly double[] LitOuter   = { 0x8a / 255.0, 0x6a / 255.0, 0x42 / 255.0 };
    internal static readonly double[] Gold      = { 1.00, 0.84, 0.20, 1.0 };  // el resaltado de siempre
    internal static readonly double[] Parchment = { 0xe9 / 255.0, 0xdd / 255.0, 0xce / 255.0, 1.0 }; // DialogDefaultTextColor
    private static readonly double[] LitText    = { 1.00, 0.96, 0.86, 1.0 };
    private static readonly double[] TextShadow = { 0.0, 0.0, 0.0, 0.65 };

    // Las fuentes de los labels. Nuevas en cada llamada porque CairoFont es
    // mutable y el color depende del slot; el acomodo depende sólo del tamaño.
    internal static CairoFont LabelFont(bool highlighted) =>
        CairoFont.WhiteSmallText().WithWeight(FontWeight.Bold)
                 .WithColor(highlighted ? LitText : Parchment);

    internal static CairoFont HubFont() =>
        CairoFont.WhiteSmallText().WithFontSize(18).WithWeight(FontWeight.Bold).WithColor(Gold);

    // Un bloque de texto ya acomodado: las líneas, y el centro del bloque
    // relativo al centro de la rueda, en píxeles escalados. Complete = false
    // si hubo que recortar. Ink[i] = dónde cae el centro de la tinta de la
    // línea i desde su origen, para centrarla sin volver a medir al dibujar.
    internal readonly record struct TextBlock(string[] Lines, double X, double Y,
                                              double LineHeight, bool Complete,
                                              double[]? Ink = null)
    {
        public static readonly TextBlock Empty = new(Array.Empty<string>(), 0, 0, 0, true);
        public double Height => Lines.Length * LineHeight;
    }

    // ── dibujo ──────────────────────────────────────────────────────────────

    // La rueda entera, centrada en (cx, cy). `grain` es la textura que el juego
    // le pone a sus diálogos (soil.png); null = sin textura.
    public static void Draw(Context ctx, TextDrawUtil text, double cx, double cy,
                            IReadOnlyList<string?> labels, int highlighted,
                            SurfacePattern? grain, bool perCharacter)
    {
        int count = labels.Count;
        if (count == 0) return;
        if (highlighted >= count) highlighted = -1;

        double r1 = GuiElement.scaled(InnerRadius);
        double r2 = GuiElement.scaled(OuterRadius);
        double hub = GuiElement.scaled(HubRadius);
        double halfGap = GuiElement.scaled(Gap) / 2;

        ctx.Save();
        ctx.Antialias = Antialias.Best;

        DrawPlate(ctx, cx, cy, r2);

        for (int i = 0; i < count; i++)
        {
            if (i == highlighted) continue;
            DrawSector(ctx, cx, cy, i, count, r1, r2, halfGap,
                       assigned: !string.IsNullOrWhiteSpace(labels[i]), lit: false, grain);
        }
        DrawHub(ctx, cx, cy, hub, grain);

        // El resaltado al final: sobresale y tiene que quedar encima de todo.
        if (highlighted >= 0)
        {
            var (px, py) = Polar(Angle(highlighted, count), GuiElement.scaled(Pop));
            DrawSector(ctx, cx + px, cy + py, highlighted, count, r1, r2, halfGap,
                       assigned: !string.IsNullOrWhiteSpace(labels[highlighted]),
                       lit: true, grain);
            DrawNotch(ctx, cx, cy, hub, Angle(highlighted, count));
        }

        for (int i = 0; i < count; i++)
        {
            string? label = labels[i];
            if (string.IsNullOrWhiteSpace(label)) continue;
            CairoFont font = LabelFont(i == highlighted);
            TextBlock block = FitSector(label, i, count, font, perCharacter);
            double ox = 0, oy = 0;
            if (i == highlighted) (ox, oy) = Polar(Angle(i, count), GuiElement.scaled(Pop));
            DrawBlock(ctx, text, font, block, cx + ox, cy + oy);
        }

        if (highlighted >= 0 && !string.IsNullOrWhiteSpace(labels[highlighted]))
        {
            CairoFont font = HubFont();
            DrawBlock(ctx, text, font, FitHub(labels[highlighted]!, font, perCharacter), cx, cy);
        }

        ctx.Restore();
    }

    // La placa oscura sobre la que van los sectores: es lo que se ve por las
    // ranuras entre sector y sector, y alrededor del centro. Debajo, dos
    // coronas de alfa bajo hacen de sombra para despegarla del mundo sin un
    // recuadro y sin pagar un blur en cada recomposición.
    private static void DrawPlate(Context ctx, double cx, double cy, double r2)
    {
        double s = GuiElement.scaled(1);
        foreach (var (grow, alpha) in new[] { (7.0, 0.10), (3.5, 0.16) })
        {
            ctx.NewPath();
            ctx.Arc(cx, cy, r2 + grow * s, 0, 2 * Math.PI);
            ctx.SetSourceRGBA(0, 0, 0, alpha);
            ctx.Fill();
        }
        ctx.NewPath();
        ctx.Arc(cx, cy, r2 + 1 * s, 0, 2 * Math.PI);
        ctx.SetSourceRGBA(Plate[0], Plate[1], Plate[2], 0.78);
        ctx.Fill();
    }

    private static void DrawSector(Context ctx, double cx, double cy, int slot, int count,
                                   double r1, double r2, double halfGap,
                                   bool assigned, bool lit, SurfacePattern? grain)
    {
        double s = GuiElement.scaled(1);
        double a1 = Angle(slot, count) - Math.PI / count;
        double a2 = Angle(slot, count) + Math.PI / count;

        SectorPath(ctx, cx, cy, r1, r2, a1, a2, halfGap);
        RadialGradient? gradient = null;
        if (lit)
        {
            gradient = new RadialGradient(cx, cy, r1, cx, cy, r2);
            gradient.AddColorStop(0, new Color(LitInner[0], LitInner[1], LitInner[2], 0.96));
            gradient.AddColorStop(1, new Color(LitOuter[0], LitOuter[1], LitOuter[2], 0.96));
            ctx.SetSource(gradient);
        }
        else
        {
            // Un slot vacío también se dibuja, más oscuro: sin él la rueda tiene
            // agujeros y no se ve dónde cae cada dirección del stick.
            double[] fill = assigned ? SectorFill : EmptyFill;
            ctx.SetSourceRGBA(fill[0], fill[1], fill[2], 0.9);
        }
        ctx.FillPreserve();
        gradient?.Dispose();
        if (grain is not null)
        {
            ctx.SetSource(grain);
            ctx.FillPreserve();
        }
        ctx.NewPath();

        // Bisel: una luz fina contra el borde de afuera, como el relieve que el
        // juego le dibuja a sus botones (EmbossRoundRectangle).
        double edge = Math.Asin(Math.Min(1, halfGap / r2));
        ctx.Arc(cx, cy, r2 - 1.5 * s, a1 + edge - Math.PI / 2, a2 - edge - Math.PI / 2);
        ctx.SetSourceRGBA(1, 0.93, 0.80, assigned || lit ? 0.12 : 0.05);
        ctx.LineWidth = 1.0 * s;
        ctx.Stroke();

        if (lit)
        {
            ctx.Arc(cx, cy, r2 - 2 * s, a1 + edge - Math.PI / 2, a2 - edge - Math.PI / 2);
            ctx.SetSourceRGBA(Gold[0], Gold[1], Gold[2], 0.95);
            ctx.LineWidth = 3.0 * s;
            ctx.Stroke();
        }
    }

    private static void DrawHub(Context ctx, double cx, double cy, double hub, SurfacePattern? grain)
    {
        double s = GuiElement.scaled(1);
        ctx.NewPath();
        ctx.Arc(cx, cy, hub, 0, 2 * Math.PI);
        ctx.SetSourceRGBA(HubFill[0], HubFill[1], HubFill[2], 0.92);
        ctx.FillPreserve();
        if (grain is not null)
        {
            ctx.SetSource(grain);
            ctx.FillPreserve();
        }
        ctx.NewPath();
        ctx.Arc(cx, cy, hub - 2 * s, 0, 2 * Math.PI);
        ctx.SetSourceRGBA(1, 0.93, 0.80, 0.07);
        ctx.LineWidth = 1.0 * s;
        ctx.Stroke();
    }

    // Una muesca dorada en el borde del centro que apunta al slot resaltado.
    private static void DrawNotch(Context ctx, double cx, double cy, double hub, double angle)
    {
        double s = GuiElement.scaled(1);
        double tip = hub + 5 * s, baseR = hub - 3 * s, half = 7 * s / hub;
        var (tx, ty) = Polar(angle, tip);
        var (lx, ly) = Polar(angle - half, baseR);
        var (rx, ry) = Polar(angle + half, baseR);
        ctx.NewPath();
        ctx.MoveTo(cx + lx, cy + ly);
        ctx.LineTo(cx + tx, cy + ty);
        ctx.LineTo(cx + rx, cy + ry);
        ctx.ClosePath();
        ctx.SetSourceRGBA(Gold[0], Gold[1], Gold[2], 0.95);
        ctx.Fill();
    }

    // El borde de un sector: arco de afuera, borde recto, arco de adentro al
    // revés, borde recto. Los bordes rectos quedan a halfGap de la recta que
    // separa este sector del vecino.
    private static void SectorPath(Context ctx, double cx, double cy, double r1, double r2,
                                   double a1, double a2, double halfGap)
    {
        double outer = Math.Asin(Math.Min(1, halfGap / r2));
        double inner = Math.Asin(Math.Min(1, halfGap / r1));
        ctx.NewPath();
        ctx.Arc(cx, cy, r2, a1 + outer - Math.PI / 2, a2 - outer - Math.PI / 2);
        ctx.ArcNegative(cx, cy, r1, a2 - inner - Math.PI / 2, a1 + inner - Math.PI / 2);
        ctx.ClosePath();
    }

    private static void DrawBlock(Context ctx, TextDrawUtil text, CairoFont font,
                                  TextBlock block, double cx, double cy)
    {
        if (block.Lines.Length == 0) return;
        double top = cy + block.Y - block.Height / 2;
        double s = Math.Max(1, Math.Round(GuiElement.scaled(1)));
        // Una sola vez por bloque: DrawTextLine dibuja con lo que tenga puesto
        // el contexto, y entre la sombra y la letra sólo cambia el color.
        font.SetupContext(ctx);
        for (int i = 0; i < block.Lines.Length; i++)
        {
            string line = block.Lines[i];
            // Centrado por la tinta, no por el avance: así una línea que empieza
            // con una letra de mucho bearing (la "J", una comilla) no se corre.
            double ink = block.Ink is { } inks && i < inks.Length ? inks[i] : InkCenter(font.GetTextExtents(line));
            double x = cx + block.X - ink;
            double y = top + i * block.LineHeight;
            ctx.SetSourceRGBA(TextShadow);
            text.DrawTextLine(ctx, font, line, x + s, y + s);
            ctx.SetSourceRGBA(font.Color);
            text.DrawTextLine(ctx, font, line, x, y);
        }
    }

    private static double InkCenter(TextExtents ext) => ext.XBearing + ext.Width / 2;

    // ── acomodo del texto ───────────────────────────────────────────────────

    // Acomodar un label cuesta decenas de mediciones de Cairo, y la rueda se
    // recompone cada vez que el stick cambia de slot. Los labels no cambian con
    // la rueda abierta, así que el resultado se guarda; la clave lleva todo lo
    // que mueve el acomodo (el color no: sólo cambia entre resaltado y no).
    private static readonly Dictionary<string, TextBlock> Cache = new();
    private const int CacheLimit = 512;

    private static string CacheKey(string kind, string text, int slot, int count,
                                   CairoFont font, bool perCharacter) =>
        string.Join('\u001f', kind, text, slot, count,
                    RuntimeEnv.GUIScale.ToString(CultureInfo.InvariantCulture),
                    font.UnscaledFontsize.ToString(CultureInfo.InvariantCulture),
                    font.FontWeight, font.Fontname, perCharacter);

    // Para medir en gpclab lo que cuesta acomodar sin la memoria.
    internal static void ForgetLayouts() => Cache.Clear();

    private static TextBlock Remember(string key, TextBlock block)
    {
        if (Cache.Count >= CacheLimit) Cache.Clear();
        Cache[key] = block;
        return block;
    }

    // Mide con memoria y con un contexto propio. CairoFont.GetTextExtents
    // vuelve a configurar la fuente en cada llamada (~27 µs cada una, medido en
    // gpclab), y el partido en líneas pide decenas de mediciones, muchas
    // repetidas, mientras prueba alturas y cantidades de líneas. El resultado
    // es el mismo: es el mismo SetupContext, hecho una vez.
    private sealed class Measurer : IDisposable
    {
        private readonly ImageSurface surface = new(Format.Argb32, 1, 1);
        private readonly Context ctx;
        private readonly Dictionary<string, double> widths = new();

        public Measurer(CairoFont font)
        {
            ctx = new Context(surface);
            font.SetupContext(ctx);
        }

        public double Width(string s)
        {
            if (!widths.TryGetValue(s, out double w)) widths[s] = w = ctx.TextExtents(s).Width;
            return w;
        }

        // El bloque elegido, con el centro de tinta de cada línea ya medido.
        public TextBlock WithInk(TextBlock block) =>
            block with { Ink = block.Lines.Select(l => InkCenter(ctx.TextExtents(l))).ToArray() };

        public void Dispose()
        {
            ctx.Dispose();
            surface.Dispose();
        }
    }

    // El label de un slot dentro de su sector: la menor cantidad de líneas con
    // la que entra entero, lo más cerca posible del medio del sector; si no
    // entra de ninguna manera, la variante que deja ver más texto, recortada.
    //
    // El bloque no va pegado a la bisectriz: en un sector diagonal el lugar
    // para una línea horizontal está corrido hacia un costado, y centrar en la
    // bisectriz desperdicia ~8 px, que es la diferencia entre "Configurar" y
    // "Configu...". Se prueba cada altura posible, cada línea toma el
    // intervalo exacto en el que entra (Sector.Interval) y el bloque se centra
    // donde esos intervalos se cruzan.
    internal static TextBlock FitSector(string label, int slot, int count, CairoFont font,
                                        bool perCharacter)
    {
        string text = Normalize(label);
        if (text.Length == 0) return TextBlock.Empty;
        string key = CacheKey("sector", text, slot, count, font, perCharacter);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        double lineH = font.GetFontExtents().Height;
        using var measurer = new Measurer(font);
        Func<string, double> measure = measurer.Width;
        Sector sector = SectorFor(slot, count);
        var (homeX, homeY) = Polar(sector.Mid, (sector.R1 + sector.R2) / 2);
        double step = Math.Max(1, GuiElement.scaled(2));
        double[] heights = Enumerable.Range(0, (int)(2 * sector.R2 / step) + 1)
                                     .Select(k => -sector.R2 + k * step)
                                     .OrderBy(y => Math.Abs(y - homeY))
                                     .ToArray();

        // Primero, entero: la menor cantidad de líneas, a la altura más cercana
        // al medio del sector. Antes de partir el texto, un descarte barato:
        // para que entre, la suma de los anchos tiene que alcanzar para el
        // texto menos los espacios que se comen los cortes de línea.
        double textW = measure(text);
        double spaceW = Math.Max(0, measure("x x") - measure("xx"));
        double slack = GuiElement.scaled(2);
        var tried = new List<(int Lines, double Y, double[] Widths, double Total)>();
        for (int lines = 1; lines <= MaxLines; lines++)
        {
            foreach (double y in heights)
            {
                if (!sector.LineWidths(y, lines, lineH, out double[] widths)) continue;
                double total = widths.Sum();
                tried.Add((lines, y, widths, total));
                if (total + (lines - 1) * spaceW + lines * slack < textW) continue;
                var fit = Fit(text, widths, measure, perCharacter);
                if (!fit.Complete) continue;
                // Con el bloque ya medido, se lo acerca al medio del sector
                // todo lo que deje el lugar que le sobra.
                var block = sector.Settle(fit.Lines, measure, y, lineH, homeX, complete: true);
                if (block is not null) return Remember(key, measurer.WithInk(block.Value));
            }
        }

        // No entra entero en ninguna parte: de las alturas con más lugar para
        // cada cantidad de líneas, la que deja ver más texto sin cortar una
        // línea del medio ("Intercamb..." / "conteni..." se lee peor que una
        // sola línea cortada al final).
        TextBlock best = TextBlock.Empty;
        var bestScore = (Clean: false, Shown: -1);
        foreach (var group in tried.GroupBy(c => c.Lines))
            foreach (var c in group.OrderByDescending(c => c.Total).Take(3))
            {
                var fit = Fit(text, c.Widths, measure, perCharacter);
                if (fit.Lines.Length == 0) continue;
                var block = sector.Settle(fit.Lines, measure, c.Y, lineH, homeX, fit.Complete);
                if (block is null) continue;
                if (Better((fit.Clean, fit.Shown), bestScore))
                {
                    best = block.Value;
                    bestScore = (fit.Clean, fit.Shown);
                }
            }
        return Remember(key, measurer.WithInk(best));
    }

    // Entre dos acomodos recortados: primero el que sólo corta la última
    // línea, después el que deja ver más caracteres.
    private static bool Better((bool Clean, int Shown) a, (bool Clean, int Shown) b) =>
        a.Clean != b.Clean ? a.Clean : a.Shown > b.Shown;

    // El label del slot resaltado, en el centro. En un círculo las líneas del
    // medio son más anchas que las de arriba y abajo, y cada una usa lo suyo.
    internal static TextBlock FitHub(string label, CairoFont font, bool perCharacter)
    {
        string text = Normalize(label);
        if (text.Length == 0) return TextBlock.Empty;
        string key = CacheKey("hub", text, 0, 0, font, perCharacter);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        double lineH = font.GetFontExtents().Height;
        using var measurer = new Measurer(font);
        Func<string, double> measure = measurer.Width;
        double r = GuiElement.scaled(HubRadius - TextInset);

        TextBlock best = TextBlock.Empty;
        var bestScore = (Clean: false, Shown: -1);
        for (int lines = 1; lines <= HubMaxLines; lines++)
        {
            double[] widths = HubLineWidths(r, lines, lineH);
            if (widths.Length == 0) break;
            var fit = Fit(text, widths, measure, perCharacter);
            if (fit.Lines.Length != lines) continue;   // ya se probó con menos
            var block = new TextBlock(fit.Lines, 0, 0, lineH, fit.Complete);
            if (fit.Complete) return Remember(key, measurer.WithInk(block));
            if (Better((fit.Clean, fit.Shown), bestScore))
            {
                best = block;
                bestScore = (fit.Clean, fit.Shown);
            }
        }
        return Remember(key, measurer.WithInk(best));
    }

    // El ancho de cada una de `lines` líneas apiladas en el centro de un círculo
    // de radio r: la cuerda en el borde de la línea más lejano al centro.
    internal static double[] HubLineWidths(double r, int lines, double lineH)
    {
        double top = -lines * lineH / 2;
        var widths = new double[lines];
        for (int i = 0; i < lines; i++)
        {
            double far = Math.Max(Math.Abs(top + i * lineH), Math.Abs(top + (i + 1) * lineH));
            if (far >= r) return Array.Empty<double>();
            widths[i] = 2 * Math.Sqrt(r * r - far * far);
        }
        return widths;
    }

    // Un texto partido: las líneas, si entró entero, si sólo se cortó la última
    // línea (Clean), y cuántos caracteres del texto quedan a la vista.
    internal readonly record struct Fitted(string[] Lines, bool Complete, bool Clean, int Shown);

    // `text` en a lo sumo widths.Length líneas, la i-ésima de widths[i]. Si
    // sobra, la última línea se lleva el resto y termina en "..."; una palabra
    // sola más ancha que su línea también.
    internal static Fitted Fit(string text, IReadOnlyList<double> widths,
                               Func<string, double> measure, bool perCharacter)
    {
        int maxLines = widths.Count;
        var wrapped = Wrap(text, widths, measure, perCharacter);
        int count = Math.Min(wrapped.Count, maxLines);
        bool complete = wrapped.Count <= maxLines, clean = true;
        var lines = new List<string>();
        int shown = 0;
        for (int i = 0; i < count; i++)
        {
            bool takesRest = i == maxLines - 1 && wrapped.Count > maxLines;
            string line = takesRest ? text[wrapped[i].Start..].Trim() : wrapped[i].Text;
            string fitted = GuiTextFit.Ellipsize(line, widths[i], measure);
            if (fitted != line)
            {
                complete = false;
                if (i < count - 1) clean = false;
            }
            if (fitted.Length == 0) continue;
            lines.Add(fitted);
            shown += fitted == line ? line.Length
                                    : Math.Max(0, fitted.Length - GuiTextFit.Ellipsis.Length);
        }
        return new Fitted(lines.ToArray(), complete, clean, shown);
    }

    // Lo mismo con todas las líneas del mismo ancho.
    internal static Fitted Fit(string text, double width, int maxLines,
                               Func<string, double> measure, bool perCharacter) =>
        Fit(text, Enumerable.Repeat(width, maxLines).ToArray(), measure, perCharacter);

    // Partido codicioso en líneas. Se corta después de un espacio, de una barra
    // o de un guion ("Mostrar/" + "Ocultar"), o después de cualquier carácter en
    // los idiomas que no separan palabras. Un pedazo más ancho que su línea
    // queda solo en ella, y Fit lo recorta.
    private static List<(int Start, string Text)> Wrap(string text, IReadOnlyList<double> widths,
                                                       Func<string, double> measure,
                                                       bool perCharacter)
    {
        var ends = new List<int>();
        TextElementEnumerator e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            char c = text[e.ElementIndex];
            if (perCharacter || c == ' ' || c == '/' || c == '-')
                ends.Add(e.ElementIndex + ((string)e.Current).Length);
        }
        if (ends.Count == 0 || ends[^1] != text.Length) ends.Add(text.Length);

        var lines = new List<(int, string)>();
        int start = 0, end = -1;
        foreach (int next in ends)
        {
            double width = widths[Math.Min(lines.Count, widths.Count - 1)];
            if (end < 0 || measure(text[start..next].TrimEnd()) <= width)
            {
                end = next;
                continue;
            }
            AddLine(lines, text, start, end);
            start = end;
            while (start < text.Length && text[start] == ' ') start++;
            end = next;
        }
        if (end > start) AddLine(lines, text, start, end);
        return lines;
    }

    private static void AddLine(List<(int, string)> lines, string text, int start, int end)
    {
        string line = text[start..end].Trim();
        if (line.Length > 0) lines.Add((start, line));
    }

    // Espacios de más, saltos de línea y tabs: un label es una sola frase.
    private static string Normalize(string label) =>
        string.Join(' ', label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Si el idioma activo parte el texto por carácter (chino, japonés), como lo
    // decide el juego en TextDrawUtil.Lineize. Afuera del juego no hay idioma.
    internal static bool BreaksPerCharacter()
    {
        try
        {
            string? locale = Lang.CurrentLocale;
            return locale is not null
                && Lang.AvailableLanguages.TryGetValue(locale, out var language)
                && language.LineBreakBehavior == EnumLinebreakBehavior.AfterCharacter;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ── geometría ───────────────────────────────────────────────────────────

    internal static double Angle(int slot, int count) => slot * 2 * Math.PI / count;

    // El punto a `radius` del centro en la dirección `angle` (y hacia abajo).
    internal static (double X, double Y) Polar(double angle, double radius) =>
        (radius * Math.Sin(angle), -radius * Math.Cos(angle));

    // La región donde puede ir el texto de un slot, en píxeles escalados y
    // relativa al centro: el sector visible menos TextInset de cada borde.
    internal static Sector SectorFor(int slot, int count)
    {
        double inset = GuiElement.scaled(TextInset);
        double mid = Angle(slot, count);
        return new Sector(mid - Math.PI / count, mid + Math.PI / count, mid,
                          GuiElement.scaled(InnerRadius) + inset,
                          GuiElement.scaled(OuterRadius) - inset,
                          GuiElement.scaled(Gap) / 2 + inset);
    }

    internal readonly record struct Sector(double A1, double A2, double Mid,
                                           double R1, double R2, double EdgeInset)
    {
        // Lo que se deja entre el texto y el borde de su región al acomodarlo.
        // Sin esto el bloque queda EXACTAMENTE sobre el borde cuando no le
        // sobra lugar, y que "entre" pasa a depender del redondeo.
        private const double Slack = 0.01;

        // ¿Entra la caja de w×h centrada en (x, y)? El sector es la
        // intersección de un disco, el complemento de otro y dos semiplanos
        // (los bordes rectos, corridos EdgeInset hacia adentro). Disco y
        // semiplanos son convexos, así que alcanza con mirar las esquinas; para
        // el agujero del centro se mira el punto de la caja más cercano a él.
        public bool Contains(double x, double y, double w, double h)
        {
            double x1 = x - w / 2, x2 = x + w / 2, y1 = y - h / 2, y2 = y + h / 2;
            double nx = Math.Clamp(0, x1, x2), ny = Math.Clamp(0, y1, y2);
            if (nx * nx + ny * ny < R1 * R1) return false;
            return Corner(x1, y1) && Corner(x2, y1) && Corner(x1, y2) && Corner(x2, y2);
        }

        private bool Corner(double px, double py)
        {
            if (px * px + py * py > R2 * R2) return false;
            // Producto cruz con la dirección de cada borde recto: la distancia
            // con signo a ese borde, positiva hacia el lado horario.
            double c1 = Math.Sin(A1) * py + Math.Cos(A1) * px;
            double c2 = Math.Sin(A2) * py + Math.Cos(A2) * px;
            return c1 >= EdgeInset && c2 <= -EdgeInset;
        }

        // El intervalo de x en el que entra una caja que ocupa la franja
        // horizontal [ya, yb]. Vacío (L > R) si no entra en ninguna parte.
        // Cada borde recto es una cota lineal en x que se aprieta en uno de los
        // dos extremos de la franja; el círculo de afuera, en el extremo más
        // lejano al centro; el agujero, en el más cercano, y ahí puede partir
        // el intervalo en dos: se queda el más ancho.
        public (double L, double R) Interval(double ya, double yb)
        {
            double l = double.NegativeInfinity, r = double.PositiveInfinity;
            // Borde anterior (en sentido horario): cos(A1)·x ≥ inset − sin(A1)·y.
            // Borde siguiente: cos(A2)·x ≤ −inset − sin(A2)·y.
            if (!Bound(Math.Cos(A1), EdgeInset - Math.Sin(A1) * ya, atLeast: true, ref l, ref r)
                || !Bound(Math.Cos(A1), EdgeInset - Math.Sin(A1) * yb, atLeast: true, ref l, ref r)
                || !Bound(Math.Cos(A2), -EdgeInset - Math.Sin(A2) * ya, atLeast: false, ref l, ref r)
                || !Bound(Math.Cos(A2), -EdgeInset - Math.Sin(A2) * yb, atLeast: false, ref l, ref r))
                return (1, 0);

            double far = Math.Max(ya * ya, yb * yb);
            if (far > R2 * R2) return (1, 0);
            double reach = Math.Sqrt(R2 * R2 - far);
            l = Math.Max(l, -reach);
            r = Math.Min(r, reach);

            double near = ya <= 0 && yb >= 0 ? 0 : Math.Min(ya * ya, yb * yb);
            if (near < R1 * R1)
            {
                double hole = Math.Sqrt(R1 * R1 - near);
                double leftR = Math.Min(r, -hole), rightL = Math.Max(l, hole);
                if (leftR - l >= r - rightL) r = leftR; else l = rightL;
            }
            return (l, r);
        }

        // a·x ≥ b (atLeast) o a·x ≤ b, aplicado a [l, r]. False si no hay x.
        private static bool Bound(double a, double b, bool atLeast, ref double l, ref double r)
        {
            if (Math.Abs(a) < 1e-9) return atLeast ? b <= 0 : b >= 0;
            double x = b / a;
            if (atLeast == a > 0) l = Math.Max(l, x); else r = Math.Min(r, x);
            return true;
        }

        // Los anchos de las líneas de un bloque de `lines` líneas centrado en
        // la altura y, todas centradas en el medio del cruce de sus intervalos.
        // False si alguna no entra o si no se cruzan.
        public bool LineWidths(double y, int lines, double lineH, out double[] widths)
        {
            widths = Array.Empty<double>();
            double top = y - lines * lineH / 2;
            var spans = new (double L, double R)[lines];
            double l = double.NegativeInfinity, r = double.PositiveInfinity;
            for (int i = 0; i < lines; i++)
            {
                spans[i] = Interval(top + i * lineH, top + (i + 1) * lineH);
                if (spans[i].R - spans[i].L < 1) return false;
                l = Math.Max(l, spans[i].L);
                r = Math.Min(r, spans[i].R);
            }
            if (r - l < 1) return false;
            double x = (l + r) / 2;
            widths = new double[lines];
            for (int i = 0; i < lines; i++)
                widths[i] = 2 * (Math.Min(x - spans[i].L, spans[i].R - x) - Slack);
            return true;
        }

        // El bloque ya partido, centrado en la altura y: se corre en x hacia
        // homeX lo que permita el lugar que sobra en cada línea. Null si con
        // ese alto no entra (pasa cuando el texto usó menos líneas que las que
        // se midieron, y el bloque, más bajo, quedó en otras franjas).
        public TextBlock? Settle(string[] lines, Func<string, double> measure, double y,
                                 double lineH, double homeX, bool complete)
        {
            double top = y - lines.Length * lineH / 2;
            double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
            for (int i = 0; i < lines.Length; i++)
            {
                var (l, r) = Interval(top + i * lineH, top + (i + 1) * lineH);
                double half = measure(lines[i]) / 2;
                lo = Math.Max(lo, l + half + Slack);
                hi = Math.Min(hi, r - half - Slack);
            }
            if (lo > hi) return null;
            return new TextBlock(lines, Math.Clamp(homeX, lo, hi), y, lineH, complete);
        }

        // ¿Entra el bloque tal como se va a dibujar?
        public bool Holds(TextBlock block, Func<string, double> measure)
        {
            if (block.Lines.Length == 0) return true;
            double top = block.Y - block.Height / 2;
            for (int i = 0; i < block.Lines.Length; i++)
            {
                double ly = top + (i + 0.5) * block.LineHeight;
                if (!Contains(block.X, ly, measure(block.Lines[i]), block.LineHeight)) return false;
            }
            return true;
        }
    }
}
