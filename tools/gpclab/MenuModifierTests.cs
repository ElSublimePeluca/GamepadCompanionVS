using System;
using GamepadCompanion.Input;
using GamepadCompanion.Toggles;

namespace GamepadCompanion.Lab;

// L3/R3 con un menú abierto (pedido de pngwn contra 1.16.0). Eran dos quejas de
// la misma regla:
//
//   1. Con el teclado, Shift+clic en un slot lo manda al otro inventario. Con el
//      mando apretaba R3, el HUD decía "(AGACHARSE)", pero el clic salía normal:
//      el toggle se suspendía con el menú abierto desde v0.1.0.
//   2. L3/R3 en un menú cambiaban correr/agacharse para cuando lo cerrara.
//
// Ahora en un menú L3/R3 son Ctrl-clic y Shift-clic, aparte de correr/agacharse,
// arrancan apagados en cada menú y se tiran al cerrarlo. Acá se fija esa regla
// sin el juego: qué cambia cada pulsación y qué tecla se proyecta.
internal static class MenuModifierTests
{
    private static int failures;

    public static int Run()
    {
        Console.WriteLine("\n  L3/R3 con un menú abierto");
        Presses();
        Projection();
        MenuHasMouse();
        return failures;
    }

    // Qué cuenta como "un menú" para L3/R3: uno que se queda con el mouse, como
    // decide ClientMain.UpdateFreeMouse pero sin la tecla de soltarlo (Alt).
    private static void MenuHasMouse()
    {
        Check("un diálogo modal, en el modo normal, es un menú",
              GamepadInputDriver.MenuHasMouse(modal: true, anyWantsFreeMouse: false, immersive: false) &&
              GamepadInputDriver.MenuHasMouse(modal: true, anyWantsFreeMouse: true,  immersive: false));
        Check("sin diálogo modal no hay menú",
              !GamepadInputDriver.MenuHasMouse(modal: false, anyWantsFreeMouse: true, immersive: false));
        // Mouse inmersivo: un cofre o el inventario (PrefersUngrabbedMouse =
        // false) le dejan la cámara al jugador, y ahí Shift con el teclado agacha.
        // Si contara como menú, el Shift-clic de R3 agacharía al personaje
        // (SystemPlayerControl lo deja pasar con el mouse capturado), y abrir el
        // cofre agachado lo levantaría, con riesgo de caerse de un borde.
        Check("mouse inmersivo con un cofre: no es menú, L3/R3 siguen siendo del mundo",
              !GamepadInputDriver.MenuHasMouse(modal: true, anyWantsFreeMouse: false, immersive: true));
        Check("mouse inmersivo con algo que pide el mouse (el manual): sí",
              GamepadInputDriver.MenuHasMouse(modal: true, anyWantsFreeMouse: true, immersive: true));
    }

    private static void Presses()
    {
        var t = new ToggleManager(LayoutTests.FakeApi());

        t.PressSticks(l3: false, r3: true);
        Check("en el mundo, R3 es agacharse", t.ShiftActive && !t.MenuShift);

        t.SetMenu(true);
        Check("abrir un menú no prende el Shift-clic aunque se esté agachado",
              t.InMenu && !t.MenuShift && t.ShiftActive);

        t.PressSticks(l3: false, r3: true);
        Check("en el menú, R3 prende el Shift-clic y no toca agacharse",
              t.MenuShift && t.ShiftActive);
        t.PressSticks(l3: true, r3: false);
        Check("y L3 el Ctrl-clic, sin tocar correr", t.MenuCtrl && !t.CtrlActive);

        // Un cofre con el inventario encima, o pasar de uno a otro sin cerrar
        // todo: sigue siendo el mismo menú.
        t.SetMenu(true);
        Check("mientras quede un menú abierto, lo prendido sigue",
              t.MenuShift && t.MenuCtrl);

        t.SetMenu(false);
        Check("al cerrar, Shift-clic y Ctrl-clic se tiran",
              !t.InMenu && !t.MenuShift && !t.MenuCtrl);
        Check("y correr/agacharse quedan como antes de abrir (pedido 3)",
              t.ShiftActive && !t.CtrlActive);

        t.SetMenu(true);
        Check("el menú siguiente arranca con los clics normales",
              !t.MenuShift && !t.MenuCtrl);

        // Apretarlos varias veces en el menú y cerrar: lo del mundo, intacto.
        for (int i = 0; i < 3; i++) t.PressSticks(l3: true, r3: true);
        t.SetMenu(false);
        Check("toquetear L3/R3 en un menú no cambia nada en el mundo",
              t.ShiftActive && !t.CtrlActive);
    }

    private static void Projection()
    {
        // Projects(injecting, inMenu, suspended, menuOn, worldOn)
        Check("en un menú con Shift-clic prendido, se proyecta Shift",
              ToggleManager.Projects(true, inMenu: true, suspended: true, menuOn: true, worldOn: false));
        Check("en un menú, agacharse prendido NO hace shift-clic (la razón de v0.1.0)",
              !ToggleManager.Projects(true, inMenu: true, suspended: true, menuOn: false, worldOn: true));
        Check("en el mundo, agacharse se proyecta",
              ToggleManager.Projects(true, inMenu: false, suspended: false, menuOn: false, worldOn: true));
        Check("con el mouse libre sin menú (tecla de soltar el mouse), suspendido como siempre",
              !ToggleManager.Projects(true, inMenu: false, suspended: true, menuOn: false, worldOn: true));
        Check("sin mando o sin foco, nada",
              !ToggleManager.Projects(false, inMenu: true, suspended: true, menuOn: true, worldOn: true) &&
              !ToggleManager.Projects(false, inMenu: false, suspended: false, menuOn: true, worldOn: true));
    }

    private static void Check(string what, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine($"    [{(ok ? "ok" : "NO")}] {what}");
    }
}
