using System.Collections.Generic;

namespace GamepadCompanion.Input;

// Mantener un botón repite lo que hace, como una tecla de teclado: el toque
// dispara una vez, y si se lo mantiene vuelve a disparar a los Delay segundos y
// después cada Interval.
//
// Lo usan dos cosas que tienen que sentirse igual, y las dos las pidió pngwn: el
// hotbar (ButtonMapper: los bumpers en la disposición nueva, el D-pad ←/→ en la
// clásica) y el D-pad recorriendo un menú o el teclado virtual (MenuDPad), que
// pidió justamente "como el hotbar con los bumpers".
//
// Una repetición sólo sigue a un flanco que este mismo HoldRepeat vio. Un botón
// que ya venía apretado de otro contexto (se cerró el menú, se cerró la rueda)
// no se pone a repetir solo: hay que soltarlo y volver a apretarlo, igual que el
// flanco, que tampoco se dispara a destiempo. Hasta 1.16.0 el hotbar sí lo
// hacía: en la clásica, cerrar un menú con el D-pad ← apretado arrancaba a
// recorrer el hotbar a los 0,4 s sin que nadie hubiera apretado nada.
internal sealed class HoldRepeat
{
    // Los números de un teclado: un retardo largo para que un toque no dispare
    // dos, y después ~8 por segundo, que es cruzar los 10 slots del hotbar en
    // poco más de un segundo sin que se escape.
    internal const float Delay    = 0.40f;
    internal const float Interval = 0.12f;

    // Cota por frame: un frame largo (carga de chunks, alt-tab) puede acumular
    // medio segundo, y escupir veinte slots de golpe es peor que perder
    // repeticiones.
    internal const int MaxPerFrame = 4;

    // Cuánto falta para la próxima repetición, por botón. Sin entrada = ese botón
    // no repite: está suelto, o apretado desde antes de un flanco que hayamos visto.
    private readonly Dictionary<GamepadButton, float> remaining = new();

    // Cuántas REPETICIONES vencen en este frame, sin contar el toque. El toque lo
    // dispara el que llama, con su propio WasPressed (ver Presses).
    public int Repeats(GamepadButton button, bool down, bool wasDown, float dt)
    {
        if (!down)
        {
            remaining.Remove(button);
            return 0;
        }

        // Flanco: arranca el retardo inicial y en este frame no repite nada.
        if (!wasDown)
        {
            remaining[button] = Delay;
            return 0;
        }

        if (!remaining.TryGetValue(button, out float left)) return 0;

        left -= dt;
        int n = 0;
        while (left <= 0f && n < MaxPerFrame)
        {
            n++;
            left += Interval;
        }
        remaining[button] = left > 0f ? left : Interval;
        return n;
    }

    // El toque más las repeticiones: cuántas veces hay que hacer la acción en
    // este frame.
    public int Presses(GamepadButton button, bool down, bool wasDown, float dt)
        => (down && !wasDown ? 1 : 0) + Repeats(button, down, wasDown, dt);

    // Este botón deja de repetir hasta su próximo flanco.
    public void Forget(GamepadButton button) => remaining.Remove(button);

    // Ídem, todos. Para cuando el dueño deja de recibir ticks (se cerró el menú,
    // se abrió la rueda encima): sin esto, un botón mantenido desde ahí retomaría
    // la repetición en cuanto el contexto volviera, sin un flanco nuevo.
    public void Clear() => remaining.Clear();
}
