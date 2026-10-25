namespace GamepadCompanion.Input;

// Cuántas veces "se apretó" cada dirección del D-pad en este tick: el toque más
// las repeticiones de mantenerla.
public readonly record struct DPadPresses(int Up, int Down, int Left, int Right)
{
    public bool Any => Up + Down + Left + Right > 0;
}

// El D-pad recorriendo un menú (el cursor virtual, el zoom del mapa) o el teclado
// virtual. Mantener una dirección la repite con los tiempos de HoldRepeat, los
// mismos del hotbar. Pedido de pngwn: cruzar los slots del inventario con el
// D-pad mantenido, como el hotbar con los bumpers; el stick derecho mueve el
// cursor libre, pero dice que con el stick se maneja peor.
//
// La excepción es el botón de la rueda cuando está en el D-pad (↑ en la
// disposición nueva). En un menú mantenerlo 0,4 s abre la rueda
// (RadialMenuDialog.OpeningFor), y eso también lo pidió pngwn en 1.15.0, así
// que esa dirección no repite: el toque sigue moviendo el cursor, como antes.
// En la clásica la rueda está en LB y repiten las cuatro.
public sealed class MenuDPad
{
    private readonly HoldRepeat repeat = new();

    // wheel: el botón que abre la rueda manteniéndolo, que entonces no repite.
    // null cuando la rueda no puede abrirse con el D-pad (el teclado virtual).
    public DPadPresses Step(GamepadState current, GamepadState previous,
                            float dt, GamepadButton? wheel)
    {
        return new DPadPresses(
            Count(GamepadButton.DPadUp),
            Count(GamepadButton.DPadDown),
            Count(GamepadButton.DPadLeft),
            Count(GamepadButton.DPadRight));

        int Count(GamepadButton button)
        {
            bool down = current.IsDown(button);
            bool wasDown = previous.IsDown(button);
            if (button != wheel) return repeat.Presses(button, down, wasDown, dt);
            repeat.Forget(button);
            return down && !wasDown ? 1 : 0;
        }
    }

    // El dueño deja de mirar el D-pad (se cerró el menú, se abrió la rueda o el
    // teclado encima): una dirección que se siga manteniendo no vuelve a repetir
    // sin un toque nuevo. Ver HoldRepeat.Clear.
    public void Reset() => repeat.Clear();
}
