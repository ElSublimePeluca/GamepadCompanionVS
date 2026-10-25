using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamepadCompanion.Actions;
using GamepadCompanion.Input;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace GamepadCompanion.Lab;

// Mantener un botón repite (pedido de pngwn contra 1.16.0): el D-pad recorriendo
// un menú o el teclado virtual, con los mismos tiempos que el hotbar con los
// bumpers, que es lo que él tomó de ejemplo.
//
// Lo que se fija acá:
//   - los tiempos (0,4 s y después cada 0,12 s) y la cota por frame largo;
//   - que sólo repite lo que se apretó en ese contexto: un botón que venía
//     apretado de antes no arranca a repetir solo;
//   - que en la disposición nueva D-pad ↑ en un menú no repite, porque
//     mantenerlo abre la rueda;
//   - que el hotbar, que pasó a usar el mismo HoldRepeat, se siente igual que en
//     1.16.0, salvo el caso de arriba (cerrar un menú con el D-pad ← apretado en
//     la clásica lo recorría solo).
internal static class HoldRepeatTests
{
    private static int failures;

    // 60 fps. Los tiempos se comparan con tolerancia de un frame: sumar 1/60 en
    // float no da exacto.
    private const float Frame = 1f / 60f;

    public static int Run()
    {
        Console.WriteLine("\n  mantener un botón repite");
        Timing();
        Contexts();
        Console.WriteLine("\n  el D-pad en un menú y en el teclado virtual");
        DPad();
        Console.WriteLine("\n  el hotbar con el mismo repetidor");
        Hotbar();
        return failures;
    }

    private static void Timing()
    {
        Check("un toque dispara una vez",
              Presses(new HoldRepeat(), Down(1), Up(30)).SequenceEqual(new[] { 0 }));
        Check("mantener menos de 0,4 s, también una",
              Presses(new HoldRepeat(), Down(23), Up(30)).SequenceEqual(new[] { 0 }));

        var held = Presses(new HoldRepeat(), Down(150));
        float first = held.Count > 1 ? (held[1] - held[0]) * Frame : -1;
        Check($"mantenido, la primera repetición llega a los 0,4 s (llegó a los {first:0.000} s)",
              Near(first, HoldRepeat.Delay));

        // Las siguientes, cada 0,12 s: se mide el promedio de varias porque a
        // 60 fps 0,12 s son 7,2 frames y los saltos alternan 7 y 8.
        var gaps = held.Skip(1).Zip(held.Skip(2), (a, b) => (b - a) * Frame).ToList();
        float avg = gaps.Count > 0 ? gaps.Average() : -1;
        Check($"y después una cada 0,12 s (promedio {avg:0.000} s en {gaps.Count})",
              gaps.Count >= 8 && Math.Abs(avg - HoldRepeat.Interval) < 0.005f);

        // 2,5 s mantenido: el toque, la de los 0,4 s y una cada 0,12 s hasta 2,5.
        int expected = 1 + 1 + (int)Math.Floor((2.5 - HoldRepeat.Delay) / HoldRepeat.Interval);
        int got = Presses(new HoldRepeat(), Down(150)).Count;
        Check($"2,5 s mantenido son {expected} (±1): {got}", Math.Abs(got - expected) <= 1);

        // Un frame de dos segundos (carga de chunks, alt-tab) no escupe 13
        // repeticiones de golpe.
        var r = new HoldRepeat();
        r.Presses(GamepadButton.DPadDown, down: true, wasDown: false, Frame);
        int burst = r.Presses(GamepadButton.DPadDown, down: true, wasDown: true, 2f);
        Check($"un frame larguísimo dispara a lo sumo {HoldRepeat.MaxPerFrame} ({burst})",
              burst == HoldRepeat.MaxPerFrame);
    }

    private static void Contexts()
    {
        Check("un botón que venía apretado de antes no repite",
              Presses(new HoldRepeat(), startDown: true, Down(150)).Count == 0);

        // Repitiendo, el dueño deja de mirar (se cerró el menú) y vuelve con el
        // botón todavía apretado: hace falta un toque nuevo.
        var r = new HoldRepeat();
        var before = Presses(r, Down(40));
        r.Clear();
        var after = Presses(r, startDown: true, Down(120));
        Check("después de Clear, mantenerlo no retoma la repetición",
              before.Count >= 2 && after.Count == 0);
        Check("soltar y volver a apretar sí",
              Presses(r, startDown: true, Up(1), Down(1)).SequenceEqual(new[] { 1 }));
    }

    private static void DPad()
    {
        // Disposición nueva: la rueda está en ↑ y mantenerlo en un menú la abre.
        Check("nueva: ↑ mantenido en un menú es sólo el toque (la rueda se abre aparte)",
              Count(GamepadButton.DPadUp, wheel: GamepadButton.DPadUp, frames: 150) == 1);
        Check("nueva: ↓, ← y → repiten",
              new[] { GamepadButton.DPadDown, GamepadButton.DPadLeft, GamepadButton.DPadRight }
                  .All(b => Count(b, wheel: GamepadButton.DPadUp, frames: 150) > 10));
        Check("clásica (rueda en LB): ↑ también repite",
              Count(GamepadButton.DPadUp, wheel: GamepadButton.LeftBumper, frames: 150) > 10);
        Check("teclado virtual (sin rueda): ↑ repite",
              Count(GamepadButton.DPadUp, wheel: null, frames: 150) > 10);

        // Repitiendo ↓ en un menú, se abre la rueda encima (o se cierra el menú)
        // y el driver hace Reset. Al volver con ↓ todavía apretado, quieto.
        var dpad = new MenuDPad();
        GamepadState idle = Pad(), down = Pad(GamepadButton.DPadDown);
        int moved = dpad.Step(down, idle, Frame, wheel: null).Down;
        for (int i = 0; i < 40; i++) moved += dpad.Step(down, down, Frame, wheel: null).Down;
        dpad.Reset();
        int resumed = 0;
        for (int i = 0; i < 120; i++) resumed += dpad.Step(down, down, Frame, wheel: null).Down;
        Check("después de Reset, la dirección mantenida no sigue sola",
              moved >= 2 && resumed == 0);
    }

    private static void Hotbar()
    {
        var hotbar = new FakeHotbar();
        var modern = Mapper(GamepadLayoutKind.Modern, hotbar);

        int changes = HoldButton(modern, hotbar, GamepadButton.RightBumper, frames: 150, menuOpen: false);
        int reference = Presses(new HoldRepeat(), Down(150)).Count;
        Check($"nueva: RB mantenido 2,5 s recorre {changes} slots, igual que el repetidor ({reference})",
              changes == reference && changes > 10);

        Check("un toque de LB es un slot",
              HoldButton(modern, hotbar, GamepadButton.LeftBumper, frames: 1, menuOpen: false) == 1);

        // Clásica: el hotbar está en el D-pad ←/→, que en un menú sólo mueve el
        // cursor. Apretar ← en el inventario y cerrarlo sin soltar no es pedir
        // el hotbar: hasta 1.16.0 a los 0,4 s se ponía a recorrerlo solo.
        var classic = Mapper(GamepadLayoutKind.Classic, hotbar);
        int start = hotbar.Changes;
        GamepadState idle = Pad(), left = Pad(GamepadButton.DPadLeft);
        Tick(classic, idle, left, menuOpen: true);
        for (int i = 0; i < 30; i++) Tick(classic, left, left, menuOpen: true);
        for (int i = 0; i < 120; i++) Tick(classic, left, left, menuOpen: false);
        Check("clásica: cerrar un menú con ← apretado no recorre el hotbar",
              hotbar.Changes == start);

        Tick(classic, left, idle, menuOpen: false);
        int again = HoldButton(classic, hotbar, GamepadButton.DPadLeft, frames: 150, menuOpen: false);
        Check("y soltándolo y volviendo a apretar, recorre como siempre",
              again == reference);
    }

    // ── andamio ───────────────────────────────────────────────────────────────

    private static (bool Down, int Frames) Down(int frames) => (true, frames);
    private static (bool Down, int Frames) Up(int frames) => (false, frames);

    private static List<int> Presses(HoldRepeat r, params (bool Down, int Frames)[] runs)
        => Presses(r, startDown: false, runs);

    // En qué frames dispara (uno por disparo; con un frame largo puede repetirse
    // el número).
    private static List<int> Presses(HoldRepeat r, bool startDown,
                                     params (bool Down, int Frames)[] runs)
    {
        var at = new List<int>();
        bool wasDown = startDown;
        int frame = 0;
        foreach (var (down, frames) in runs)
            for (int i = 0; i < frames; i++, frame++)
            {
                int n = r.Presses(GamepadButton.DPadDown, down, wasDown, Frame);
                for (int k = 0; k < n; k++) at.Add(frame);
                wasDown = down;
            }
        return at;
    }

    private static int Count(GamepadButton button, GamepadButton? wheel, int frames)
    {
        var dpad = new MenuDPad();
        GamepadState idle = Pad(), down = Pad(button);
        var total = dpad.Step(down, idle, Frame, wheel);
        int sum = Of(total, button);
        for (int i = 1; i < frames; i++) sum += Of(dpad.Step(down, down, Frame, wheel), button);
        return sum;

        static int Of(DPadPresses p, GamepadButton b) => b switch
        {
            GamepadButton.DPadUp   => p.Up,
            GamepadButton.DPadDown => p.Down,
            GamepadButton.DPadLeft => p.Left,
            _                      => p.Right,
        };
    }

    // Aprieta el botón desde suelto, lo mantiene `frames` frames y lo suelta.
    // Devuelve cuántas veces cambió el slot activo.
    private static int HoldButton(ButtonMapper mapper, FakeHotbar hotbar,
                                  GamepadButton button, int frames, bool menuOpen)
    {
        int before = hotbar.Changes;
        GamepadState idle = Pad(), down = Pad(button);
        Tick(mapper, idle, down, menuOpen);
        for (int i = 1; i < frames; i++) Tick(mapper, down, down, menuOpen);
        Tick(mapper, down, idle, menuOpen);
        return hotbar.Changes - before;
    }

    // La misma secuencia que el driver por tick.
    private static void Tick(ButtonMapper mapper, GamepadState previous,
                             GamepadState current, bool menuOpen)
    {
        mapper.ApplyHoldPresses(current, previous, menuOpen);
        mapper.Apply(current, previous, Frame, menuOpen);
        mapper.ApplyHoldReleases(current);
    }

    private static ButtonMapper Mapper(GamepadLayoutKind kind, FakeHotbar hotbar)
    {
        ICoreClientAPI capi = hotbar.Api();
        return new ButtonMapper(capi)
        {
            Bindings = new ButtonBindings { Layout = GamepadLayout.Build(kind, capi) },
        };
    }

    private static GamepadState Pad(params GamepadButton[] down)
    {
        ushort bits = 0;
        foreach (var b in down) bits |= (ushort)(1 << (int)b);
        return new GamepadState(bits, 0, 0, 0, 0, 0, 0);
    }

    private static bool Near(float seconds, float target)
        => seconds >= target - 0.001f && seconds <= target + Frame + 0.001f;

    private static void Check(string what, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine($"    [{(ok ? "ok" : "NO")}] {what}");
    }

    // Cuenta las veces que se ejecutó hotbarPrev/hotbarNext. El inventario de
    // verdad no se puede simular (DispatchProxy no puede implementar
    // IClientPlayer: IPlayer tiene un miembro interno), pero no hace falta:
    // BuiltinActions.ChangeHotbarSlot lee capi.World exactamente una vez por
    // ejecución, y con null se corta ahí. En el camino de ButtonMapper nadie más
    // lo lee, así que cada lectura es un cambio de slot.
    private sealed class FakeHotbar
    {
        public int Changes;

        public ICoreClientAPI Api()
        {
            var input = DispatchProxy.Create<IInputAPI, Stub>();
            ((Stub)(object)input).Handler = (m, _) => m.Name == "GetHotKeyByCode"
                ? null
                : throw new NotSupportedException("IInputAPI." + m.Name);

            var capi = DispatchProxy.Create<ICoreClientAPI, Stub>();
            ((Stub)(object)capi).Handler = (m, _) =>
            {
                switch (m.Name)
                {
                    case "get_World": Changes++; return null;
                    case "get_Input": return input;
                    default: throw new NotSupportedException("ICoreClientAPI." + m.Name);
                }
            };
            return capi;
        }
    }
}
