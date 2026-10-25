using GamepadCompanion.Input;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace GamepadCompanion.Toggles;

// Toggles de Ctrl y Shift accionados con L3 y R3.
//
// El engine de VS separa dos roles para cada modificador:
//   - Sprint / Sneak: estado de movimiento (correr, agacharse). Lo escribimos
//     directo a EntityControls.* (mismo patrón que MovementMapper).
//   - CtrlKey / ShiftKey: rol modificador para clicks (Ctrl+Click, Shift+Click,
//     Ctrl+Shift+RClick para colocar herramienta). EntityControls.CtrlKey/ShiftKey
//     son outputs derivados — el engine los recalcula cada frame leyendo
//     ClientMain.KeyboardState[ControlLeft|ShiftLeft]. Por eso escribir a
//     EntityControls directamente activa la animación/sprint pero no llega al
//     click handler. La fuente autoritativa es el array de KeyboardState.
// Detalle: hacemos OR con KeyboardStateRaw para no pisar la tecla física si el
// usuario también la está apretando (caso teclado + gamepad simultáneo).
//
// Dos juegos de estado, según haya un menú abierto o no:
//
//   - En el mundo, L3/R3 prenden y apagan CORRER y AGACHARSE (CtrlActive,
//     ShiftActive). Si se abre un menú quedan en suspenso, sin proyectarse, y
//     vuelven solos al cerrarlo.
//   - Con un menú abierto, L3/R3 prenden y apagan Ctrl y Shift SÓLO PARA LOS
//     CLICS (MenuCtrl, MenuShift): shift-clic en un slot lo manda al otro
//     inventario, en la salida del crafteo craftea todo, etc. Arrancan apagados
//     en cada menú y se tiran al cerrarlo, y no tocan correr ni agacharse.
//
// Hasta 1.16.0 había un solo juego: L3/R3 en un menú cambiaban correr/agacharse
// para cuando se cerrara, y como el toggle se suspendía con el menú abierto, el
// clic nunca salía con Shift aunque el HUD dijera "(AGACHARSE)". Lo reportó
// pngwn, que esperaba lo contrario en las dos cosas: el mover rápido, y
// encontrar correr/agacharse como los había dejado.
//
// "Un menú" es uno que se queda con el mouse (GamepadInputDriver.MenuHasMouse):
// con el modo de mouse inmersivo del juego, un cofre o el inventario no cuentan,
// porque ahí la cámara sigue siendo del jugador y Shift con el teclado agacha y
// hace shift-clic a la vez. L3/R3 hacen lo mismo que esa tecla.
//
// Por eso proyectar Shift en un menú no agacha al personaje: con el mouse libre,
// SystemPlayerControl.OnGameTick calcula Sneak y Sprint como `tecla && grabbed`,
// y sólo CtrlKey/ShiftKey copian la tecla pelada. La excepción es mantener la
// tecla de soltar el mouse (Alt) con el menú abierto, que lo recaptura mientras
// dure, igual que con el teclado. Los hotkeys y los campos de texto miran los
// modificadores del propio KeyEvent, no este array.
public sealed class ToggleManager
{
    private const int KeyShiftLeft   = 1; // GlKeys.ShiftLeft
    private const int KeyControlLeft = 3; // GlKeys.ControlLeft

    private readonly ICoreClientAPI capi;

    // Correr y agacharse: los toggles del mundo.
    public bool CtrlActive { get; private set; }
    public bool ShiftActive { get; private set; }
    public bool PrecisionActive { get; private set; }

    // Ctrl-clic y Shift-clic, los de L3/R3 con un menú abierto (ver arriba).
    public bool InMenu { get; private set; }
    public bool MenuCtrl { get; private set; }
    public bool MenuShift { get; private set; }

    // Lo que efectivamente proyectamos este frame (el toggle que corresponda al
    // contexto, prendido, y el driver inyectando). Lo lee ScreenInputMirror en el
    // commit: el espejo tiene que reflejar lo que escribimos, no lo que el toggle
    // "quisiera". El HUD también: un toggle prendido que no se proyecta va entre
    // paréntesis.
    public bool ProjectedCtrl  { get; private set; }
    public bool ProjectedShift { get; private set; }

    // Si el mando estaba inyectando en la última proyección (conectado y con la
    // ventana enfocada). Sin mando, el HUD no tiene por qué hablar de Ctrl-clic
    // y Shift-clic en los menús: L3/R3 no existen.
    public bool Injecting { get; private set; }

    // Los toggles del mundo en suspenso: mouse libre (un diálogo abierto, la
    // tecla de soltar el mouse, ventana sin foco). Con un menú abierto lo que
    // manda son los del menú, que no se suspenden.
    public bool Suspended => !capi.Input.MouseGrabbed;

    // Lo llama el builtin "precisionToggle". Estado público para que
    // ToggleHudOverlay lo muestre como un toggle más junto a CORRER/AGACHARSE.
    public void TogglePrecision() => PrecisionActive = !PrecisionActive;

    public ToggleManager(ICoreClientAPI capi)
    {
        this.capi = capi;
    }

    // menuOpen: hay un menú que se queda con el mouse (ver arriba).
    public void OnTick(GamepadState current, GamepadState previous, bool menuOpen)
    {
        SetMenu(menuOpen);
        PressSticks(current.WasPressed(GamepadButton.LeftStick, previous),
                    current.WasPressed(GamepadButton.RightStick, previous));

        // La proyección a KeyboardState ya NO se hace acá: la llama el driver
        // en su `finally`, para que corra también en los caminos donde este
        // OnTick ni se alcanza (gamepad desconectado, ventana sin foco, radial
        // abierto, teclado virtual). Antes esos cuatro caminos dejaban el
        // último valor congelado en vez de soltarlo.
        if (Suspended || InMenu) return;

        ApplyToEntityControls();
    }

    // Lo que hace una pulsación de L3 o R3, según dónde se esté. Interna y sin el
    // juego para poder probarla (gpclab selftest).
    internal void PressSticks(bool l3, bool r3)
    {
        if (InMenu)
        {
            if (l3) MenuCtrl  = !MenuCtrl;
            if (r3) MenuShift = !MenuShift;
            return;
        }
        if (l3) CtrlActive  = !CtrlActive;
        if (r3) ShiftActive = !ShiftActive;
    }

    // Entrar o salir de un menú. Cada menú arranca con los clics normales, y lo
    // que se prendió en uno no pasa ni al siguiente ni al mundo. "Un menú" es
    // mientras haya alguno abierto: un cofre con el inventario encima, o
    // pasar de uno a otro sin cerrar todo, siguen siendo el mismo.
    internal void SetMenu(bool open)
    {
        if (open == InMenu) return;
        InMenu = open;
        MenuCtrl = MenuShift = false;
    }

    // Qué se proyecta como tecla: en un menú, el toggle del menú; en el mundo,
    // el del mundo si no está en suspenso. Pura, para gpclab.
    internal static bool Projects(bool injecting, bool inMenu, bool suspended,
                                  bool menuOn, bool worldOn)
        => injecting && (inMenu ? menuOn : !suspended && worldOn);

    // KeyboardState SIEMPRE se proyecta — incluso cuando suspendido, incluso
    // con el gamepad desenchufado — para que no quede sticky en `true` al
    // abrir un GuiDialog. El engine solo muta KeyboardState[Shift] en eventos
    // KeyDown/KeyUp reales del SO; si dejáramos de escribir cuando suspended,
    // el último `true` que dejamos sobreviviría y todos los clicks del mouse
    // en inventario serían silenciosamente shift+click. Cuando suspended,
    // proyectamos solo el estado físico raw — salvo que haya un menú abierto y
    // el Shift-clic del menú esté prendido, que es justamente pedir eso.
    //
    // `injecting` = false es el caso "el mod no está inyectando nada este
    // frame" (sin gamepad, sin foco): baja la proyección a solo-físico sin
    // tocar los toggles, así se recuperan solos al volver.
    //
    // `menuOpen` va también acá, y no sólo en OnTick, porque éste es el único
    // punto que corre en TODOS los ticks: un menú que se cierra con el mando
    // desconectado o con la rueda abierta tiene que tirar igual su Shift-clic.
    //
    // "Siempre" tiene un límite: solo tocamos la tecla que estamos proyectando
    // o que proyectamos el frame anterior y hay que devolver. Escribir
    // `state[K] = raw[K]` cuando no proyectamos nada NO es neutro — state y raw
    // divergen legítimamente: ClientMain.OnKeyDown escribe raw temprano pero
    // state recién al final, después de cuatro early-returns (TriggerKeyDown
    // handled, hotkey global, CaptureAllInputs, ClientSystem que marca
    // Handled). Igualarlos por las nuestras resucitaría teclas que el engine
    // decidió no anotar, y encima lo haríamos 60 veces por segundo aunque el
    // usuario no tenga gamepad enchufado.
    private bool projectedCtrlLast;
    private bool projectedShiftLast;

    public void ProjectKeyboardState(bool injecting, bool menuOpen)
    {
        SetMenu(menuOpen);
        Injecting = injecting;
        bool suspended = Suspended;
        ProjectedCtrl  = Projects(injecting, InMenu, suspended, MenuCtrl,  CtrlActive);
        ProjectedShift = Projects(injecting, InMenu, suspended, MenuShift, ShiftActive);

        // Proyectar o devolver: en los dos casos hay que escribir. Si no es
        // ninguno de los dos, el array no es asunto nuestro.
        bool touchCtrl  = ProjectedCtrl  || projectedCtrlLast;
        bool touchShift = ProjectedShift || projectedShiftLast;
        if (!touchCtrl && !touchShift) return;

        if (capi.World is not ClientMain client) return;

        var state = client.KeyboardState;
        var raw   = client.KeyboardStateRaw;
        if (state is null || raw is null) return;
        if (state.Length <= KeyControlLeft || raw.Length <= KeyControlLeft) return;

        // OR del estado físico raw: si la tecla está apretada físicamente nunca
        // la pisamos a false. Cuando hay que proyectar, sumamos true. Cuando no,
        // el array vuelve naturalmente al raw.
        if (touchCtrl)
            state[KeyControlLeft] = ProjectedCtrl  || raw[KeyControlLeft];
        if (touchShift)
            state[KeyShiftLeft]   = ProjectedShift || raw[KeyShiftLeft];

        // Recién acá, después de que la escritura efectivamente salió: si
        // volvimos por el cast o por un array nulo, seguimos debiendo la
        // devolución y la reintentamos el frame siguiente.
        projectedCtrlLast  = ProjectedCtrl;
        projectedShiftLast = ProjectedShift;
    }

    private void ApplyToEntityControls()
    {
        var controls = capi.World?.Player?.Entity?.Controls;
        if (controls is null) return;

        // Sprint/Sneak son flags de input del entity, no derivados de KeyboardState.
        // Escribirlos directo es el patrón validado en MovementMapper.
        if (CtrlActive)  controls.Sprint = true;
        if (ShiftActive) controls.Sneak  = true;
    }
}
