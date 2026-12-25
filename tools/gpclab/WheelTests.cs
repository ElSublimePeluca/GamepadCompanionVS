using System;
using System.Linq;
using System.Reflection;
using GamepadCompanion.Gui;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace GamepadCompanion.Lab;

// La rueda (WheelPainter). Lo que se protege es la promesa del rediseño: ningún
// label sale de su sector, por largo que sea, y el sector que se dibuja es el
// que elige el stick.
//
// Dos clases de pruebas:
//   · el partido en líneas, con una medición falsa de ancho fijo por carácter:
//     así los resultados son exactos y no dependen de la fuente de la máquina;
//   · la geometría, con la medición REAL de Cairo y verificando con
//     Sector.Holds, que mira las esquinas de cada línea contra el sector, y no
//     con el cálculo de intervalos que usa el acomodo. Lo que se afirma acá
//     vale con cualquier fuente: que entre, no cuánto texto entra.
internal static class WheelTests
{
    private static int failures;

    // Cualquier cosa que pueda llegar como label: defaults, hotkeys de vanilla
    // de los más largos que hay, composites, una palabra sin cortes, CJK, emoji.
    private static readonly string[] Labels =
    {
        "Chat",
        "Personaje",
        "Teclado virtual",
        "Mostrar/Ocultar informacion de bloques y entidades",
        "Mostrar/Ocultar sobreposição de informações de blocos e entidades",
        "Показать/скрыть информацию о блоках и сущностях",
        "Personaje + Manual + Chat + Teclado virtual",
        "Supercalifragilisticoespialidosoyunpocomastodavia",
        "  espacios   de\tmás\ny saltos  ",
        "😀 emoji 😀😀😀 en el medio 😀",
        "-/-/-/-/-/-/-/-/-/-/-/-/-/-/-/-/-/-",
        "显示/隐藏方块和实体信息",
    };

    public static int Run()
    {
        Console.WriteLine("\n  rueda");
        float keep = RuntimeEnv.GUIScale;
        try
        {
            Wrapping();
            SlotsMatchTheStick();
            NothingLeavesItsSector();
            HubStaysInside();
        }
        finally
        {
            RuntimeEnv.GUIScale = keep;
        }
        return failures;
    }

    // 10 px por carácter (por elemento de texto, para que un emoji cuente uno).
    private static double Mono(string s) =>
        10.0 * new System.Globalization.StringInfo(s).LengthInTextElements;

    private static void Wrapping()
    {
        var two = WheelPainter.Fit("Teclado virtual", 80, 2, Mono, false);
        Check("parte en el espacio", two.Lines.SequenceEqual(new[] { "Teclado", "virtual" }) && two.Complete,
              string.Join(" | ", two.Lines));

        var slash = WheelPainter.Fit("Mostrar/Ocultar", 90, 2, Mono, false);
        Check("parte después de la barra y la deja arriba",
              slash.Lines.SequenceEqual(new[] { "Mostrar/", "Ocultar" }), string.Join(" | ", slash.Lines));

        var cut = WheelPainter.Fit("uno dos tres cuatro cinco seis", 80, 2, Mono, false);
        Check("lo que sobra va a la última línea, con puntos suspensivos",
              cut.Lines.Length == 2 && cut.Lines[1].EndsWith(GuiTextFit.Ellipsis) && !cut.Complete && cut.Clean,
              string.Join(" | ", cut.Lines));
        Check("ninguna línea se pasa de su ancho", cut.Lines.All(l => Mono(l) <= 80),
              string.Join(" | ", cut.Lines.Select(l => $"{l}={Mono(l)}")));

        var word = WheelPainter.Fit("Supercalifragilistico y algo", new[] { 80.0, 80.0 }, Mono, false);
        Check("una palabra más ancha que la línea se recorta y no se parte al medio",
              word.Lines[0].EndsWith(GuiTextFit.Ellipsis) && Mono(word.Lines[0]) <= 80,
              string.Join(" | ", word.Lines));
        Check("… y ese acomodo no cuenta como prolijo (cortó una línea del medio)",
              !word.Clean, $"Clean={word.Clean}");

        var cjk = WheelPainter.Fit("中文标签测试", 30, 2, Mono, perCharacter: true);
        Check("chino: parte por carácter", cjk.Lines.SequenceEqual(new[] { "中文标", "签测试" }) && cjk.Complete,
              string.Join(" | ", cjk.Lines));

        var emoji = WheelPainter.Fit("😀😀😀😀😀😀", 20, 3, Mono, perCharacter: true);
        Check("no parte un emoji (par subrogado) al medio",
              emoji.Lines.Length == 3 &&
              emoji.Lines.All(l => !char.IsLowSurrogate(l[0]) && !char.IsHighSurrogate(l[^1])),
              string.Join(" | ", emoji.Lines));

        var variable = WheelPainter.Fit("aaaa bbbb cccc", new[] { 50.0, 90.0 }, Mono, false);
        Check("cada línea usa su propio ancho",
              variable.Lines.SequenceEqual(new[] { "aaaa", "bbbb cccc" }), string.Join(" | ", variable.Lines));

        Check("texto vacío: ninguna línea",
              WheelPainter.Fit("", 80, 2, Mono, false).Lines.Length == 0, null);
    }

    // El sector que se dibuja para el slot i tiene que estar en la dirección
    // que RadialMenuDialog.ComputeSlot traduce a i. Si se desfasan, el usuario
    // ve resaltado un slot y ejecuta otro.
    private static void SlotsMatchTheStick()
    {
        MethodInfo? compute = typeof(RadialMenuDialog).GetMethod(
            "ComputeSlot", BindingFlags.NonPublic | BindingFlags.Static);
        if (!Check("RadialMenuDialog.ComputeSlot sigue existiendo", compute is not null, null)) return;

        RuntimeEnv.GUIScale = 1f;
        int count = Actions.SlotBindings.SlotCount;
        bool all = true;
        string? first = null;
        for (int slot = 0; slot < count; slot++)
        {
            var sector = WheelPainter.SectorFor(slot, count);
            var (x, y) = WheelPainter.Polar(sector.Mid, (sector.R1 + sector.R2) / 2);
            // En pantalla la y crece hacia abajo; en el stick, arriba es +1.
            int picked = (int)compute!.Invoke(null, new object[] { (float)(x / 200), (float)(-y / 200) })!;
            bool inside = sector.Contains(x, y, 1, 1);
            if (picked != slot || !inside)
            {
                all = false;
                first ??= $"slot {slot}: el stick elige {picked}, adentro={inside}";
            }
        }
        Check("cada sector está donde el stick elige ese slot", all, first);
    }

    private static void NothingLeavesItsSector()
    {
        int count = Actions.SlotBindings.SlotCount;
        foreach (float scale in new[] { 0.75f, 1f, 1.25f, 2f })
        {
            RuntimeEnv.GUIScale = scale;
            WheelPainter.ForgetLayouts();
            CairoFont font = WheelPainter.LabelFont(false);
            Func<string, double> measure = s => font.GetTextExtents(s).Width;
            string? problem = null;
            int truncated = 0;
            foreach (string label in Labels)
            {
                bool perCharacter = label.Any(c => c >= 0x4e00 && c <= 0x9fff);
                for (int slot = 0; slot < count && problem is null; slot++)
                {
                    var block = WheelPainter.FitSector(label, slot, count, font, perCharacter);
                    var sector = WheelPainter.SectorFor(slot, count);
                    if (block.Lines.Length > WheelPainter.MaxLines)
                        problem = $"slot {slot}: {block.Lines.Length} líneas para \"{label}\"";
                    else if (!sector.Holds(block, measure))
                        problem = $"slot {slot}: \"{string.Join(" | ", block.Lines)}\" se sale del sector";
                    else if (!block.Complete && !block.Lines.Any(l => l.EndsWith(GuiTextFit.Ellipsis)))
                        problem = $"slot {slot}: recortó \"{label}\" sin avisar con puntos suspensivos";
                    else if (block.Lines.Length == 0)
                        problem = $"slot {slot}: no dibuja nada para \"{label}\"";
                    if (!block.Complete) truncated++;
                }
            }
            Check($"GUIScale {scale}: ningún label sale de su sector ({Labels.Length} labels × {count} slots, " +
                  $"{truncated} recortados)", problem is null, problem);
        }
    }

    private static void HubStaysInside()
    {
        foreach (float scale in new[] { 0.75f, 1f, 2f })
        {
            RuntimeEnv.GUIScale = scale;
            WheelPainter.ForgetLayouts();
            CairoFont font = WheelPainter.HubFont();
            double r = GuiElement.scaled(WheelPainter.HubRadius);
            string? problem = null;
            foreach (string label in Labels)
            {
                var block = WheelPainter.FitHub(label, font, false);
                double top = block.Y - block.Height / 2;
                for (int i = 0; i < block.Lines.Length && problem is null; i++)
                {
                    double w = font.GetTextExtents(block.Lines[i]).Width;
                    double y0 = top + i * block.LineHeight, y1 = y0 + block.LineHeight;
                    double far = Math.Max(Math.Abs(y0), Math.Abs(y1));
                    if (block.Lines.Length > WheelPainter.HubMaxLines)
                        problem = $"{block.Lines.Length} líneas para \"{label}\"";
                    else if ((w / 2) * (w / 2) + far * far > r * r)
                        problem = $"\"{block.Lines[i]}\" se sale del centro";
                }
            }
            Check($"GUIScale {scale}: el label del centro no se sale del círculo", problem is null, problem);
        }
    }

    private static bool Check(string what, bool ok, string? got)
    {
        if (!ok) failures++;
        Console.WriteLine($"    [{(ok ? "ok" : "NO")}] {what}" + (ok || got is null ? "" : $"  → {got}"));
        return ok;
    }
}
