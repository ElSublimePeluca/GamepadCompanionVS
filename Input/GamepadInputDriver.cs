using System.Collections.Generic;
using System.Linq;
using GamepadCompanion.Gui;
using GamepadCompanion.Toggles;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vintagestory.API.Client;

namespace GamepadCompanion.Input;

// Orquestador del input del gamepad. Recibe el GamepadState por tick y delega
// a los mappers especializados.
public sealed class GamepadInputDriver
{
    private readonly ICoreClientAPI capi;
    private readonly GamepadCompanionConfig config;
    private readonly ButtonMapper buttons;
    private readonly MovementMapper movement;
    private readonly CameraMapper camera;
    private readonly TriggerMapper triggers;
    private readonly ToggleManager toggles;
    private readonly RadialMenuDialog radial;
    private readonly VirtualCursor cursor;
    private readonly CursorClickMapper cursorClicks;
    private readonly CursorNavigator cursorNavigator;
    private readonly WorldMapZoomMapper worldMapZoom;
    // El D-pad en un menú, con la repetición de mantenerlo ya sumada. Lo
    // consumen el cursor y el zoom del mapa.
    private readonly MenuDPad menuDPad = new();

    public ToggleManager Toggles => toggles;
    public RadialMenuDialog Radial => radial;
    public VirtualCursor Cursor => cursor;
    public ButtonMapper Buttons => buttons;

    // Teclado virtual on-screen. Cuando está abierto, el driver routea
    // todo el gamepad input al dialog (DPad navega, A presiona, B cierra)
    // y skipea las demás capas de mapeo para no superponer acciones.
    private VirtualKeyboardDialog? virtualKeyboard;
    public VirtualKeyboardDialog VirtualKeyboard =>
        virtualKeyboard ??= new VirtualKeyboardDialog(capi);

    // El teclado virtual que se abre solo con el manual (ver HandbookKeyboard).
    private readonly HandbookKeyboard handbookKeyboard;

    // Los diálogos que ya tenían ignoreNextKeyPress al empezar el tick (ver
    // SwallowedKeyPress). Se reusa entre ticks para no alocar por frame.
    private readonly HashSet<GuiDialog> flaggedBeforeTick = new();

    public GamepadInputDriver(ICoreClientAPI capi, GamepadCompanionConfig config)
    {
        this.capi = capi;
        this.config = config;
        cursor = new VirtualCursor(capi);
        buttons = new ButtonMapper(capi);
        movement = new MovementMapper(capi);
        camera = new CameraMapper(capi, config);
        triggers = new TriggerMapper(capi, buttons);
        toggles = new ToggleManager(capi);
        radial = new RadialMenuDialog(capi);
        cursorClicks = new CursorClickMapper(capi, cursor, buttons);
        cursorNavigator = new CursorNavigator(capi, cursor);
        worldMapZoom = new WorldMapZoomMapper(capi);
        handbookKeyboard = new HandbookKeyboard(capi, () => VirtualKeyboard);
    }

    // El tick real está en OnTickCore. Este wrapper existe por una sola razón:
    // la proyección del estado sintético (ClientMain.KeyboardState de los
    // toggles, los estáticos de ScreenManager y los botones de OpenTK que lee
    // ImGui) tiene que correr en TODOS los caminos, no en el camino feliz.
    // Antes había cuatro `return` (gamepad desconectado, sin foco, radial,
    // teclado virtual) por encima de toggles.OnTick, y encima
    // ClientEventManager.TriggerRenderStage no tiene try/catch: una excepción
    // de un handler de otro mod, disparada desde adentro de nuestro click
    // sintético, se lleva puesto el resto del tick. Con el commit en un
    // `finally`, todo eso pasa de "estado latcheado" a "se corrige en el
    // frame siguiente".
    public void OnTick(GamepadState current, GamepadState previous, float dt)
    {
        bool injecting = current.IsConnected && IsWindowFocused();
        // Lo vuelve a prender CursorClickMapper.Apply si hay cursor este tick.
        cursorClicks.ClearHeld();
        // Dos fotos de "antes": qué diálogos ya tenían ignoreNextKeyPress, y si
        // el manual ya estaba abierto. Los eventos físicos llegan ENTRE ticks,
        // así que lo que cambie de acá al `finally` lo hizo el mando (ver
        // SwallowedKeyPress y HandbookKeyboard).
        if (injecting)
            SwallowedKeyPress.Snapshot(capi.Gui.LoadedGuis, flaggedBeforeTick);
        handbookKeyboard.BeginTick(injecting);
        try
        {
            OnTickCore(current, previous, dt, injecting);
        }
        finally
        {
            // El menú se mira de nuevo acá, después de todo lo que pudo abrir o
            // cerrar uno en este tick, y en todos los caminos: es lo que decide
            // si L3/R3 son correr/agacharse o Ctrl-clic/Shift-clic.
            toggles.ProjectKeyboardState(injecting, menuOpen: MenuHasMouseOrLast());
            triggers.ProjectMouseKeyCodes(injecting);
            ScreenInputMirror.Commit(toggles, triggers, buttons, injecting);
            NativeMouseMirror.Commit(injecting && cursorClicks.LeftHeld,
                                     injecting && cursorClicks.RightHeld);
            if (injecting)
                SwallowedKeyPress.ForgetNew(capi.Gui.LoadedGuis, flaggedBeforeTick);
            handbookKeyboard.EndTick(injecting, config.KeyboardWithHandbook);
        }
    }

    private void OnTickCore(GamepadState current, GamepadState previous,
                            float dt, bool injecting)
    {
        // Lo que se eligió en la rueda en el tick anterior. Se retira antes de
        // los early returns: un tick sin mando o sin foco lo descarta, en vez
        // de dejarlo esperando para dispararlo solo al volver.
        var confirmed = radial.TakeConfirmed();

        if (!current.IsConnected)
        {
            movement.Release();
            // triggers/cursor también: si el pad se desenchufa (o se le acaba
            // la batería) con LT apretado, este `return` corre en todos los
            // frames siguientes y el release se vuelve inalcanzable —
            // InWorldMouseState.Right quedaba latcheado hasta el alt-tab.
            triggers.Release();
            buttons.ReleaseHolds();
            DropNavigation();
            return;
        }

        // Sin foco de ventana (alt-tab) no inyectamos NADA al juego ni al mouse
        // del OS. Antes el cursor virtual seguía snapeando el mouse a la posición
        // de VS aunque estuviera en segundo plano (reportado por ElSublimePeluca).
        if (!injecting)
        {
            movement.Release();
            triggers.Release();
            buttons.ReleaseHolds();
            DropNavigation();
            return;
        }

        // Swap opcional de triggers (config): algunos controles reportan LT/RT
        // en orden distinto, o el usuario prefiere el reflejo invertido. Se
        // aplica acá, antes de todos los mappers, para que afecte por igual a
        // los triggers in-world y a los clicks del cursor virtual.
        if (config.SwapTriggers)
        {
            current  = current.WithSwappedTriggers();
            previous = previous.WithSwappedTriggers();
        }

        // Con el juego pausado (menú Escape) el render — y por ende este
        // OnTick — sigue corriendo, pero escribir flags a EntityControls
        // dispara TriggerInWorldAction. Mods de combate como CombatOverhaul
        // (overhaulliblegacycompat) enganchan esa acción y llaman
        // RegisterCallback, prohibido en pausa → crash con developermode on.
        // Movement y triggers son los únicos mappers que emiten acciones de
        // mundo, así que se gatean; cursor/radial/cámara siguen activos para
        // poder navegar menús con el control en pausa.
        bool paused = capi.IsGamePaused;

        // La acción de la rueda va ANTES de mirar qué hay abierto, así el resto
        // de este tick ya ve lo que abrió (el teclado virtual, un diálogo). Y
        // corre también en pausa, a diferencia de movement y triggers: es una
        // elección explícita, como un botón con su binding, y con el manual
        // abierto en single player el juego está pausado justo cuando se pide
        // el teclado (ver RadialMenuDialog.TakeConfirmed).
        confirmed?.Execute(capi);

        bool vkbdOpen     = virtualKeyboard is not null && virtualKeyboard.IsOpened();
        bool cursorActive = AnyModalDialogOpen();

        // El radial corre primero. Si está activo, los demás mappers (cámara,
        // botones, triggers, toggles) se saltan: el R stick selecciona slot,
        // B cancela. Movement sigue habilitado a propósito — caminar mientras
        // se elige slot es UX estándar.
        //
        // Con qué botón se abre lo decide el layout, y CÓMO lo decide
        // RadialMenuDialog.OpeningFor. Si el botón es del D-pad (layout nuevo:
        // ↑), con un diálogo abierto el toque mueve el cursor y mantenerlo abre
        // la rueda, y con el teclado virtual abierto ↑ es del teclado y nada
        // más. Con LB (layout clásico) no hay conflicto y la rueda se abre al
        // apretar en todos lados.
        // Ojo: el radial es un HudElement, así que NO cuenta en
        // AnyModalDialogOpen() y calcular cursorActive antes es seguro.
        //
        // wheelBusy cuenta también el tick en que la rueda se CIERRA. TryClose
        // cierra en el acto, así que cuando B la cancela IsActive ya es false,
        // y hasta 1.14.0 ese tick seguía de largo hasta ButtonMapper con el
        // flanco de B fresco. B es "soltar ítem o cerrar diálogo": cancelar la
        // rueda tiraba lo que había en la mano, o cerraba el menú de abajo.
        bool wheelWasOpen = radial.IsActive;
        radial.OnGamepadTick(current, previous, dt,
            RadialMenuDialog.OpeningFor(radial.OpenButton,
                                        menuOpen: cursorActive,
                                        keyboardOpen: vkbdOpen));
        bool wheelBusy = wheelWasOpen || radial.IsActive;

        // Movement se proyecta SIEMPRE, aunque el resultado sea "ninguna tecla":
        // MovementMapper escribe a ClientMain.KeyboardState, que es persistente,
        // así que saltearse un tick dejaría la última tecla sticky. Caminar
        // mientras se elige slot en el radial es UX estándar y se mantiene; el
        // salto sí se corta cuando A significa otra cosa (teclado virtual) o
        // cuando el engine no lo aceptaría igual (dialog abierto).
        movement.Apply(current,
                       allowMove: !paused && !vkbdOpen,
                       allowJump: !paused && !vkbdOpen && !wheelBusy
                                  && !cursorActive);

        if (wheelBusy)
        {
            triggers.Release();
            buttons.ReleaseHolds();
            // La rueda puede abrirse encima del teclado virtual (LB en la
            // clásica), y entonces el teclado se pierde estos ticks.
            DropNavigation();
            return;
        }

        // Teclado virtual: cuando está abierto, lo controla todo. DPad
        // navega, A presiona la tecla seleccionada, B cierra. Skipeamos
        // cursor/camera/triggers/buttons para que ningún otro mapper
        // pise el input.
        if (vkbdOpen)
        {
            triggers.Release();
            buttons.ReleaseHolds();
            HideCursor();
            virtualKeyboard!.OnGamepadTick(current, previous, dt);
            return;
        }

        // Teclas mantenidas: el press va ANTES de la etapa de clicks para que
        // "mantener el modificador + gatillo" funcione aunque los dos edges
        // caigan en el mismo tick (el mod que lee el modificador lo lee en el
        // MouseDown). El release va después, ver ButtonMapper.ApplyHoldPresses.
        buttons.ApplyHoldPresses(current, previous, menuOpen: cursorActive);

        // Cursor virtual aparece SIEMPRE que hay un GuiDialog (modal) abierto.
        // Stick derecho: lo mueve libre, como un mouse. DPad: salta al slot,
        // celda o botón más cercano en esa dirección, y mantenido sigue
        // saltando (MenuDPad). RT o A hacen click izquierdo (un solo botón, ver
        // CursorClickMapper) y LT el derecho.
        //
        // Hasta el issue #9 el stick sólo lo movía con RB mantenido y el DPad
        // saltaba 52 px a ciegas. Por qué existía ese RB, y por qué ya no hace
        // falta, está en CursorNavigator.
        if (cursorActive)
        {
            // Si abrimos la dialog con LT mid-press (ej. cofre), el
            // press de LT había escrito InWorldMouseState.Right=true.
            // Hay que soltarlo o el engine re-dispara la interacción
            // y el cofre toggleaba open/close en loop.
            triggers.Release();
            int fw = capi.Render.FrameWidth;
            int fh = capi.Render.FrameHeight;
            cursor.Show(fw, fh);
            // El botón de la rueda no repite: si está en el D-pad, mantenerlo
            // en un menú es abrirla (RadialMenuDialog.OpeningFor).
            var dpad = menuDPad.Step(current, previous, dt, wheel: radial.OpenButton);
            // WorldMap (full-screen): DPad↑/↓ hacen zoom emitiendo MouseWheel
            // al dialog en vez de mover el cursor virtual. DPad←/→ siguen
            // con el paso fijo para que el cursor pueda recorrer el mapa y
            // alcanzar waypoints.
            bool worldMapZooming = worldMapZoom.Apply(dpad);
            bool moved = cursor.Update(current.RightStickX, current.RightStickY,
                                       config.Deadzone, dt, fw, fh);
            moved |= cursorNavigator.Apply(dpad, fw, fh, worldMap: worldMapZooming);
            // En un frame sin movimiento seguimos sincronizando OS/ClientMain
            // para que el render del item arrastrado en HudDropItem no se
            // quede pegado a la última posición del mouse físico.
            if (!moved) cursor.Sync();
            // Si el usuario tomó el mouse físico, no inyectamos clicks del
            // gamepad: apuntarían a la posición (vieja) del cursor virtual.
            // El mouse físico y sus botones manejan el dialog.
            if (!cursor.PhysicalOverride)
                cursorClicks.Apply(current, previous);
        }
        else
        {
            HideCursor();

            // El toggle de precisión ya no está hardcodeado acá: es el builtin
            // "precisionToggle" y lo dispara ButtonMapper desde el default del
            // layout (D-pad ↑ en el clásico, D-pad ← en el nuevo), así que
            // también se puede asignar a cualquier otro botón o a la rueda. El
            // estado sigue viviendo en ToggleManager para que ToggleHudOverlay
            // lo muestre junto a CTRL/SHIFT.
            float factor = toggles.PrecisionActive ? config.PrecisionFactor : 1f;
            camera.Apply(current, dt, factor);
            if (paused) triggers.Release();
            else triggers.Apply(current, previous);
        }

        buttons.Apply(current, previous, dt, menuOpen: cursorActive);
        buttons.ApplyHoldReleases(current);
        // Con un menú abierto L3/R3 son Ctrl-clic y Shift-clic, y no tocan
        // correr/agacharse (ver ToggleManager y MenuHasMouse).
        toggles.OnTick(current, previous, menuOpen: MenuHasMouse());
        // Ojo: la proyección a KeyboardState / ScreenManager NO va acá — va en
        // el `finally` de OnTick, que es el único punto que alcanzan también
        // los cuatro `return` de arriba.
    }

    // Soltar todo lo que estemos inyectando, pasando por el engine. Lo llama
    // el ModSystem desde Event.LeaveWorld: es el último instante en que el
    // ClientMain todavía acepta input sintético (TriggerLeaveWorld corre al
    // principio de DestroyGameSession, antes de MouseGrabbed=false y antes de
    // Dispose(), que es lo que pone `disposed = true` y convierte a
    // OnKeyUp/OnMouseUp en no-ops silenciosos). Acá es donde el MouseUp
    // todavía destraba los latches de vanilla (ground storage) y de mods
    // (CombatOverhaul).
    public void ReleaseAll()
    {
        movement.Release();
        triggers.Release();
        buttons.ReleaseHolds();
        DropNavigation();
        toggles.ProjectKeyboardState(injecting: false, menuOpen: false);
        triggers.ProjectMouseKeyCodes(injecting: false);
    }

    // Sin menú (o con la rueda o el teclado encima): el cursor se esconde, y el
    // D-pad del menú se olvida de lo que venía manteniendo, para no retomar la
    // repetición sin un toque nuevo cuando el menú vuelva a ser suyo.
    private void HideCursor()
    {
        cursor.Hide();
        menuDPad.Reset();
    }

    // Lo mismo, y además para el teclado virtual: los caminos que cortan antes
    // de llegar a él (mando desconectado, ventana sin foco, rueda abierta) le
    // quitan ticks si está abierto, y una dirección mantenida a través de eso
    // no tiene que retomar la repetición sola.
    private void DropNavigation()
    {
        HideCursor();
        virtualKeyboard?.ForgetDPad();
    }

    private bool AnyModalDialogOpen()
    {
        return capi.Gui.OpenedGuis.Any(d =>
            d is not null && d.IsOpened() &&
            d.DialogType == EnumDialogType.Dialog);
    }

    // ¿Hay un menú que se queda con el mouse? Decide si L3/R3 son
    // correr/agacharse o Ctrl-clic/Shift-clic (ToggleManager). Casi siempre es
    // lo mismo que AnyModalDialogOpen, salvo con el "modo de mouse inmersivo"
    // del juego: ahí un cofre o el inventario le dejan la cámara al jugador (se
    // mantiene Alt para soltar el mouse), y Shift con el teclado agacha y hace
    // shift-clic a la vez. L3/R3 hacen lo mismo: siguen siendo los del mundo.
    private bool MenuHasMouse()
    {
        bool modal = false, wantsFreeMouse = false;
        foreach (var d in capi.Gui.OpenedGuis)
        {
            if (d is null || !d.IsOpened() || d.DialogType != EnumDialogType.Dialog)
                continue;
            modal = true;
            wantsFreeMouse |= d.PrefersUngrabbedMouse;
        }
        return MenuHasMouse(modal, wantsFreeMouse,
                            immersive: capi.Settings.Bool["immersiveMouseMode"]);
    }

    // La condición con la que ClientMain.UpdateFreeMouse suelta el mouse por un
    // menú, sin la tecla de soltarlo a mano (Alt). Ésa es momentánea: con un
    // "mantener Alt" en A (RKN Crafting), apretar A en un menú no puede
    // apagarle el Shift-clic.
    internal static bool MenuHasMouse(bool modal, bool anyWantsFreeMouse,
                                      bool immersive)
        => modal && (anyWantsFreeMouse || !immersive);

    // La misma pregunta desde el `finally`, que tiene que llegar siempre a los
    // espejos de abajo. DialogType y PrefersUngrabbedMouse pueden ser getters
    // de otro mod: si uno tira, seguimos con lo último que sabíamos.
    private bool reportedMenuScanFailure;

    private bool MenuHasMouseOrLast()
    {
        try
        {
            return MenuHasMouse();
        }
        catch (System.Exception e)
        {
            if (!reportedMenuScanFailure)
            {
                reportedMenuScanFailure = true;
                capi.Logger.Warning(
                    "GamepadCompanion: could not inspect the open dialogs: {0}", e);
            }
            return toggles.InMenu;
        }
    }

    // El contexto GL está current en el hilo de render donde corre OnTick, así
    // que GetCurrentContext devuelve la ventana de VS. window==null (edge o
    // headless) → asumimos foco para no romper.
    private static unsafe bool IsWindowFocused()
    {
        var window = GLFW.GetCurrentContext();
        return window == null
            || GLFW.GetWindowAttrib(window, WindowAttributeGetBool.Focused);
    }
}
