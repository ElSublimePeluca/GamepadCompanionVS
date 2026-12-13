using System;
using System.Collections.Generic;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vintagestory.API.Common;

namespace GamepadCompanion.Input;

// Lee el joystick directamente vía GLFW joystick raw API — sin pasar por
// el sistema de "gamepad mapping" de GLFW (que rechazó el mapping del Cyclone 2
// silenciosamente, sin forma de diagnosticar). Asume por default layout xpad:
// botones 0..10 en orden A,B,X,Y,LB,RB,Back,Start,Guide,L3,R3,
// axes 0..5 en orden LX,LY,LT,RX,RY,RT, dpad como axes 6/7 o como hat 0.
//
// Detecta estos layouts, por firma o por nombre:
//   Xpad        — Linux xpad clásico. Default fallback.
//                 axes: LX,LY,LT,RX,RY,RT (0..5)
//                 buttons: A,B,X,Y,LB,RB,Back,Start,Guide,L3,R3 (0..10)
//   Ds4Amazon   — PS4-DInput "estándar Sony", visto en el control
//                 "Wired Controller" (Amazon B0CZ3WKF58, Ubsvaky LBE-PS4) y
//                 en el DualShock 4 de Sony en Windows ("Wireless
//                 Controller", 054C:09CC). Es el orden del descriptor HID del
//                 DS4, así que también cae acá un DS4 en Linux sin el driver
//                 Sony del kernel (hid-generic).
//                 Firma: a3 Y a4 ambos ≈ -1 al primer poll (los dos triggers
//                 signed en posiciones 3/4 en reposo). Hay que pedir AMBOS,
//                 no uno solo, porque WinXInput también reporta a4 signed
//                 (LT) — chequeando los dos a la vez se evita el falso match.
//                 axes: LX,LY,RX,LT,RT,RY (0..5)
//                 buttons: Square,Cross,Circle,Triangle,L1,R1,L2,R2,Share,
//                 Options,L3,R3,PS,Touchpad (raw 0..13)
//   SonyDs      — Familia DualShock/DualSense manejada por el driver Sony del
//                 kernel (hid-sony / hid-playstation), y todo lo que se hace
//                 pasar por uno: GameSir Cyclone 2 en modo PS4 por USB (donde
//                 el nombre delata al fabricante) y también por Bluetooth
//                 (donde se presenta como "Wireless Controller" con el
//                 VID/PID de Sony, porque un control PS4 tiene que hacerlo
//                 para que la consola lo acepte).
//                 El orden de botones es el de evdev: BTN_SOUTH, EAST,
//                 NORTH, WEST, TL, TR, TL2, TR2, SELECT, START, MODE,
//                 THUMBL, THUMBR = 13 reales. xpad expone 11 (no tiene
//                 TL2/TR2), y esos dos de más corren Share/Options/PS/L3/R3
//                 de raw 6..10 a raw 8..12 — de ahí que con el fallback xpad
//                 los gatillos disparen Back/Start y los botones centrales
//                 caigan en Guide/L3/R3.
//                 Firma: vendor 0x054C en el GUID, o bien 6 axes con los
//                 triggers signed en a2/a5 (igual que xpad) pero 13 botones
//                 reales en vez de 11. Por nombre no alcanza: por BT el
//                 nombre es genérico. Y que el nombre diga GameSir tampoco
//                 prueba nada sin el vendor de Sony al lado: los GameSir de
//                 Xbox también se llaman así (ver IsGameSirInPs4Mode).
//                 axes: LX,LY,LT,RX,RY,RT (0..5) — igual a xpad
//                 face buttons: raw 0=A, 1=B, 2=Y, 3=X (X/Y swapped
//                 contra xpad en raw 2/3; A y B sí siguen xpad)
//   WinXInput   — Windows XInput vía GLFW. Reportado por springrain con
//                 8BitDo Ultimate 2C Wireless en modo Xbox, y por pngwn con
//                 "Controller (XBOX 360 for Windows)". GLFW en Windows
//                 normaliza el orden XInput a LX,LY,RX,RY,LT,RT (distinto
//                 de Linux xpad). Firma: a4 < -0.9 al primer poll (LT
//                 signed en reposo) pero a3 NO está signed (=0, RY en
//                 reposo) — eso distingue contra Ds4Amazon (a3 ∧ a4).
//                 axes: LX,LY,RX,RY,LT,RT (0..5)
//                 buttons: A,B,X,Y,LB,RB,Back,Start,L3,R3 (0..9) — sin
//                 Guide (XInput no expone la tecla Guide)
//   XboxBtHid   — Xbox One/Series por Bluetooth en Linux, manejado por el
//                 driver HID genérico del kernel (no xpad, que es solo USB).
//                 Reportado por GingeeMaestro con un Xbox One en Steam Deck.
//                 El descriptor HID de Xbox en modo BT deja huecos en los
//                 usages: raw 2 (BTN_C) y raw 5 (BTN_Z) no existen físicamente,
//                 y raw 8/9 (BTN_TL2/TR2) son los triggers en versión digital
//                 — los ignoramos para no duplicar los trigger axes.
//                 Firma: un trigger signed en a4, a3 no signed, pero
//                 btnCount >= 15, contra los 14 que reporta GLFW en Windows
//                 XInput (10 botones + 4 del hat). El device del log traía
//                 19 = 15 reales + 4 del hat.
//                 axes: LX,LY,RX,RY,RT,LT (0..5) — mismos índices que
//                 WinXInput pero los triggers vienen intercambiados
//                 (RT físico=a4, LT físico=a5), ver el switch en PollRaw.
//                 buttons: A,B,_,X,Y,_,LB,RB,LT_btn,RT_btn,Back,Start,Guide,
//                 L3,R3 (0..14). D-pad vía hat 0 (solo 6 axes).
//   LibVirtualHidXbox — el mando virtual de Xbox de libvirtualhid, la librería
//                 con la que Sunshine crea los mandos desde fines de 2026.
//                 Visto con Sunshine 2026.1127 en Linux y Moonlight en la Steam
//                 Deck: "Sunshine (libvirtualhid) X-Box Series Controller",
//                 GUID 050000005e040000130b000013050000. Copia VID/PID/versión
//                 y reporte de un Xbox Series por Bluetooth, así que los
//                 botones traen los mismos huecos que XboxBtHid (y que la línea
//                 de SDL_GameControllerDB de ese GUID). Pero su descriptor
//                 rotula los ejes a su manera, con el stick derecho en Rx/Ry y
//                 los gatillos en Z/Rz, y quedan en el orden de xpad. Por forma
//                 (gatillos en a2/a5 + 15 botones reales) caía en SonyDs: Y
//                 hacía de LB, Start de L3 y el botón Xbox de R3, y LB, RB, L3
//                 y R3 no hacían nada. Los perfiles 360/One/Series de la
//                 librería salen todos así, por uhid o por uinput.
//                 Firma: "libvirtualhid" en el nombre + vendor 0x045E + bus
//                 Bluetooth en el GUID, o sea solo Linux (ver
//                 IsLibVirtualHidXbox). A sus perfiles de PS4/PS5 (vendor de
//                 Sony), Switch Pro (Nintendo) y genérico (0x1209) no los
//                 toca: siguen por la detección de siempre.
//                 axes: LX,LY,LT,RX,RY,RT (0..5) — igual a xpad
//                 buttons: los de XboxBtHid. D-pad vía hat 0.
//   XdGamepad   — SHANWAN PS3-DInput "X-D GamePad" (vendor 0x2563). Modo
//                 secundario del control de pngwn (modelo desconocido, con
//                 lightbar verde/rojo/azul indicando modo): apretando Home
//                 5s switchea entre "Controller (XBOX 360 for Windows)" y
//                 "X-D GamePad". Solo 4 axes (sin trigger axes) y triggers
//                 expuestos como botones digitales b6/b7. Detección por
//                 nombre porque 4 axes no es una firma única.
//                 axes: LX,LY,RX,RY (0..3)
//                 buttons: A,B,X,Y,LB,RB,LT_btn,RT_btn,Back,Start,L3,R3
//                 (0..11), Guide ausente. Triggers solo digitales (0 o 1).
// Los layouts PS4 ignoran raw 6 y 7 (L2btn/R2btn) para evitar que apretar
// los triggers dispare también ghost-button actions.
public sealed class GlfwGamepadProvider : IGamepadProvider
{
    private const int MaxJoysticks = 16;
    private const int DiagnosticIntervalPolls = 60;
    private const int MinExpectedButtons = 11;
    private const int MinExpectedAxes = 6;
    private const float DpadThreshold = 0.5f;
    private const float Ds4LayoutThreshold = -0.9f;
    private const float PinnedAxisThreshold = 0.99f;

    private const int XboxBtHidMinButtons = 15;

    // Botones reales (sin contar los 4 que GLFW agrega por hat) que expone
    // un DualShock vía el driver Sony del kernel: 11 de xpad + L2/R2 en
    // versión digital (BTN_TL2/BTN_TR2).
    private const int SonyDsMinRealButtons = 13;
    private const int SonyVendorId = 0x054C;
    private const int MicrosoftVendorId = 0x045E;
    private const int BluetoothBus = 0x05;

    private enum AxisLayout
    {
        Unknown, Xpad, Ds4Amazon, SonyDs, WinXInput, XdGamepad, XboxBtHid,
        LibVirtualHidXbox,
    }

    // bit-index (orden GamepadButton) → raw button index. 11 entradas:
    // A,B,X,Y,LB,RB,Back,Start,Guide,L3,R3. -1 = botón ausente en este layout.
    //
    // Los dos mapas de PS4 son internal para que gpclab los compare contra
    // SDL_GameControllerDB, que es la referencia (y la que usa GLFW adentro).
    //
    // Ds4Amazon: el orden de los usages HID del DS4, que es como numeran los
    // botones DirectInput en Windows y hid-generic en Linux: L3, R3 y PS en
    // raw 10, 11 y 12 (SDL: `leftstick:b10, rightstick:b11, guide:b12` en las
    // entradas de 054C:05C4 y 054C:09CC, y en 49 de los 78 mandos de Windows
    // con estos mismos ejes; ninguno con Guide antes que los sticks). Hasta
    // 1.15.0 este mapa traía Guide, L3 y R3 en 10, 11 y 12, copiados del orden
    // de evdev del driver Sony de Linux (SonyDs, donde BTN_MODE va antes que
    // los sticks): con un DS4 en Windows el botón PS agachaba (llegaba como R3,
    // el toggle de Shift), R3 corría y L3 no hacía nada. Reportado por Discord
    // con un DualShock 4 v2 (054C:09CC) en Windows.
    internal static readonly int[] Ds4AmazonButtonMap = {
        1,  2,  0,  3,  4,  5,  8,  9, 12, 10, 11,
    };
    internal static readonly int[] SonyDsButtonMap = {
        0,  1,  3,  2,  4,  5,  8,  9, 10, 11, 12,
    };
    // GLFW en Windows XInput omite la tecla Guide (XInput la reserva al
    // sistema), entonces L3/R3 quedan corridos a 8/9 en vez de 9/10.
    private static readonly int[] WinXInputButtonMap = {
        0,  1,  2,  3,  4,  5,  6,  7, -1,  8,  9,
    };
    // SHANWAN PS3 "X-D GamePad": order Xbox-style (A=0 south, B=1 east), pero
    // triggers expuestos como botones digitales en raw 6/7 (leídos aparte,
    // no van al face-button map). Guide ausente en modo DInput.
    private static readonly int[] XdGamepadButtonMap = {
        0,  1,  2,  3,  4,  5,  8,  9, -1, 10, 11,
    };
    // Xbox por Bluetooth vía hid-generic: huecos en raw 2 y 5, y los triggers
    // digitales en raw 8/9 quedan fuera del map (ya vienen por a4/a5). Es
    // también el de LibVirtualHidXbox, que deja vacíos esos cuatro. Internal
    // para que gpclab lo compare con la línea de SDL del Xbox Series por BT.
    internal static readonly int[] XboxBtHidButtonMap = {
        0,  1,  3,  4,  6,  7, 10, 11, 12, 13, 14,
    };

    private readonly ILogger logger;
    private readonly GLFWCallbacks.ErrorCallback errorCallback;
    private bool disposed;
    private int? joystickId;
    private int pollsWithoutGamepad;
    private AxisLayout layout;

    // Detección del rango de los triggers. Algunos dispositivos (xpad clásico)
    // reportan los triggers en [-1, +1] con reposo en -1. Otros (varios gamepads
    // chinos modernos como GameSir Cyclone 2) reportan en [0, 1] con reposo en 0.
    // Si normalizamos asumiendo el primer rango sobre uno del segundo, los triggers
    // quedan en 0.5 en reposo → con threshold 0.5 cualquier microruido dispara
    // transiciones false que pisan los clicks del mouse físico.
    // Detectamos el rango "sticky": si alguna vez vemos un valor negativo en el
    // trigger, asumimos [-1, +1]; sino, [0, 1]. La detección ocurre naturalmente
    // dentro de los primeros polls porque los dispositivos [-1, +1] reportan -1
    // en reposo.
    private bool ltRangeSigned;
    private bool rtRangeSigned;

    // Guardia post-conexión contra devices fantasma (ver AxesLookPinned). El
    // chequeo de selección mira los ejes en el instante de elegir, y algunos
    // HID reportan todo en 0 hasta que llega su primer reporte real: ese
    // device pasaría el filtro y recién después se clavaría en -1. Si los
    // sticks están al extremo en TODOS los polls del primer par de segundos,
    // lo soltamos y volvemos a escanear. No aplica a la selección manual: si
    // el usuario eligió ese device, es el que quiere.
    private const int PhantomGuardPolls = 120;
    private bool manualSelection;
    private int pollsSinceConnect;
    private int pinnedPollsSinceConnect;

    public bool IsConnected => joystickId.HasValue;
    public string? DeviceName { get; private set; }

    // Se calcula al SELECCIONAR el device y no dentro de DetectLayout: ahí
    // varios caminos salen antes de mirar el GUID (por nombre o por firma de
    // ejes, incluido el GameSir Cyclone 2 por USB), y DetectLayout es sticky,
    // o sea que no hay segunda oportunidad. Acá pasa por AcceptGamepad, que es
    // el único embudo por el que entra un device, sea por autodetección o por
    // .gpdevice. Por lo mismo se guarda el GUID entero: DetectLayout lo usa
    // para LibVirtualHidXbox sin volver a pedírselo a GLFW, que en 3.4 de paso
    // pollea el device (y puede invalidar el puntero de ejes que tiene en mano).
    public int VendorId { get; private set; }
    private string deviceGuid = string.Empty;
    public string? PreferredDeviceName { get; set; }

    public GlfwGamepadProvider(ILogger logger)
    {
        this.logger = logger;
        errorCallback = OnGlfwError;
        GLFW.SetErrorCallback(errorCallback);
    }

    public GamepadState Poll()
    {
        if (disposed) return GamepadState.Disconnected;

        if (joystickId is int currentId && !GLFW.JoystickPresent(currentId))
            ReleaseGamepad("disconnected");

        if (!joystickId.HasValue)
        {
            // El escaneo corre en cada poll mientras no hay gamepad, así que
            // solo logueamos una vez por segundo para no inundar el log.
            bool verbose = pollsWithoutGamepad % DiagnosticIntervalPolls == 0;
            TryFindGamepad(verbose);
            if (!joystickId.HasValue)
            {
                if (verbose) LogDiagnosticScan("scan");
                pollsWithoutGamepad++;
                return GamepadState.Disconnected;
            }
            pollsWithoutGamepad = 0;
        }

        if (joystickId is not int jid) return GamepadState.Disconnected;

        return PollRaw(jid);
    }

    private unsafe void TryFindGamepad(bool verbose)
    {
        // 1. Override manual del usuario (.gpdevice). Gana sobre cualquier
        //    heurística: si alguien lo fijó a mano es justamente porque la
        //    autodetección se equivocó, así que ni filtramos ni validamos.
        string? pref = PreferredDeviceName;
        if (!string.IsNullOrWhiteSpace(pref))
        {
            for (int jid = 0; jid < MaxJoysticks; jid++)
            {
                if (!GLFW.JoystickPresent(jid)) continue;
                string name = GLFW.GetJoystickName(jid) ?? "<unknown>";
                if (name.IndexOf(pref, StringComparison.OrdinalIgnoreCase) < 0) continue;
                AcceptGamepad(jid, name, $"preferred device \"{pref}\"", manual: true);
                return;
            }
            // El device preferido no está enchufado. Caemos a autodetección
            // en vez de dejar al usuario sin control, pero lo decimos.
            if (verbose)
                logger.Notification(
                    $"GamepadCompanion: preferred device \"{pref}\" not present, " +
                    $"falling back to autodetect");
        }

        // 2. Autodetección: primer joystick con forma de gamepad que además
        //    no parezca un device fantasma.
        for (int jid = 0; jid < MaxJoysticks; jid++)
        {
            if (!GLFW.JoystickPresent(jid)) continue;

            string name = GLFW.GetJoystickName(jid) ?? "<unknown>";
            _ = GLFW.GetJoystickButtonsRaw(jid, out int btnCount);
            float* axsPtr = GLFW.GetJoystickAxesRaw(jid, out int axsCount);

            string? reject = RejectReason(name, btnCount, axsCount, axsPtr);
            if (reject is not null)
            {
                // Rate-limited igual que el scan: esto corre en cada poll.
                if (verbose)
                    logger.Notification(
                        $"GamepadCompanion: skipping jid={jid} \"{name}\" — {reject}");
                continue;
            }

            AcceptGamepad(jid, name, "autodetect", manual: false);
            return;
        }
    }

    private unsafe void AcceptGamepad(int jid, string name, string how, bool manual)
    {
        joystickId = jid;
        DeviceName = name;
        deviceGuid = GLFW.GetJoystickGUID(jid) ?? string.Empty;
        VendorId = VendorIdFromGuid(deviceGuid);
        manualSelection = manual;
        pollsSinceConnect = 0;
        pinnedPollsSinceConnect = 0;
        _ = GLFW.GetJoystickButtonsRaw(jid, out int btnCount);
        _ = GLFW.GetJoystickAxesRaw(jid, out int axsCount);
        logger.Notification(
            $"GamepadCompanion: gamepad connected on jid={jid}: {DeviceName} " +
            $"(buttons={btnCount}, axes={axsCount}) [{how}]");
        // Dejamos constancia del resto de los joysticks presentes: si elegimos
        // mal, el log del usuario ya trae las alternativas y el .gpdevice que
        // hay que tipear, sin pedirle otra corrida.
        LogDiagnosticScan("candidates at connect");
    }

    // null = el device es aceptable. Si no, el motivo del descarte.
    private static unsafe string? RejectReason(string name, int btnCount, int axsCount,
                                               float* axsPtr)
    {
        if (IsKnownNotGamepad(name)) return "known non-gamepad device";

        bool standardSig  = btnCount >= MinExpectedButtons && axsCount >= MinExpectedAxes;
        bool xdGamepadSig = IsXdGamepadName(name) && btnCount >= 12 && axsCount >= 4;
        if (!standardSig && !xdGamepadSig)
            return $"not gamepad-shaped (buttons={btnCount}, axes={axsCount})";

        if (axsPtr != null && AxesLookPinned(axsPtr, axsCount))
            return $"sticks pinned at the extreme (a0={axsPtr[0]:+0.00;-0.00;0.00} " +
                   $"a1={axsPtr[1]:+0.00;-0.00;0.00}), looks like a phantom device";

        return null;
    }

    // Un gamepad real en reposo tiene los sticks cerca de 0 — los triggers sí
    // pueden estar en -1 (varios layouts lo hacen), pero LX/LY no. Un device
    // HID que no es un gamepad suele reportar TODOS sus ejes clavados en -1
    // para siempre, y eso in-game se traduce en caminar en diagonal mientras
    // la cámara gira sola sin parar.
    // Caso real: Lyn_ en SteamOS tenía jid=0 = "ASRock LED Controller" (la
    // controladora RGB de la placa madre: 12 botones, 10 ejes, todos en -1.00
    // durante los 1770 frames del gptrace). Le ganaba la selección al Steam
    // Controller y el personaje giraba en círculos mirando arriba a la
    // izquierda sin tocar nada.
    // Rechazar y seguir escaneando es seguro incluso ante un falso positivo:
    // la selección se rehace en cada poll mientras no hay gamepad, así que un
    // control real que arrancó con el stick a fondo entra apenas lo sueltan.
    private static unsafe bool AxesLookPinned(float* axsPtr, int axsCount) =>
        axsCount >= 2
        && Math.Abs(axsPtr[0]) >= PinnedAxisThreshold
        && Math.Abs(axsPtr[1]) >= PinnedAxisThreshold;

    // Joysticks-shaped que no son gamepads (teclados/mouse con botones programables
    // que el kernel también expone como /dev/input/js*). Crece con cada caso real.
    private static bool IsKnownNotGamepad(string name) =>
        name.Contains("Keychron",       StringComparison.OrdinalIgnoreCase) ||
        name.Contains("LED Controller", StringComparison.OrdinalIgnoreCase);

    // SHANWAN PS3 DInput modes: 4 axes + triggers como botones. No pasan el
    // filtro estándar de MinExpectedAxes=6, hay que matchearlos por nombre.
    private static bool IsXdGamepadName(string name) =>
        name.Contains("X-D GamePad", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("SHANWAN",     StringComparison.OrdinalIgnoreCase);

    // Un GameSir en modo PS4: el nombre trae al fabricante (el Cyclone 2 se
    // presenta como "Guangzhou Chicken Run Network Technology Co., Ltd.
    // Wireless Controller") y el GUID trae el vendor de Sony, que es lo que
    // hace que el kernel lo maneje con su driver de DualShock y los botones
    // salgan en el orden de SonyDs.
    // El nombre solo no alcanza, y hasta 1.17.1 era lo único que se miraba. El
    // driver xpad de Linux nombra por tabla a los GameSir que hablan protocolo
    // de Xbox ("GameSir G7 Pro", "GameSir G7 SE", "GameSir T4 Kaleid", "GameSir
    // Nova Lite", "GameSir Nova 2 Lite"), con el vendor propio de GameSir
    // (0x3537) y el layout de xpad de siempre: 11 botones reales, gatillos en
    // a2/a5. Entraban como SonyDs y quedaba todo corrido: X e Y cruzados, Back
    // y Start muertos, el botón Xbox hacía de Back, L3 de Start y R3 de Guide,
    // y la cruceta hacia arriba o a la derecha apretaba además L3 o R3 (los
    // botones sintéticos del hat caen justo en raw 11 y 12). Reportado en
    // ModDB con un G7 Pro (3537:109c). El Cyclone 2 en modo Xbox se salvaba de
    // casualidad: no está en esa tabla y xpad lo deja como "Generic X-Box pad".
    // Tampoco son SonyDs los GameSir con vendor propio que SDL_GameControllerDB
    // trae para Linux fuera de xpad (K1, Kaleid Flux, Tegenaria Lite): ahí
    // figuran con los botones y los ejes de XboxBtHid. Ninguna entrada de SDL
    // con vendor 0x3537 tiene el orden de SonyDs. Internal y pura para probarla
    // en gpclab.
    internal static bool IsGameSirInPs4Mode(string name, string guid) =>
        VendorIdFromGuid(guid) == SonyVendorId
        && (name.Contains("Chicken Run", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("GameSir",     StringComparison.OrdinalIgnoreCase));

    // libvirtualhid nombra sus mandos "(libvirtualhid) X-Box Series Controller"
    // y el host le antepone el suyo ("Sunshine "). El vendor deja afuera los
    // perfiles de Sony y el genérico de la misma librería, que no traen este
    // layout. El bus lo limita a Linux, que es donde está verificado: es el
    // único sistema donde GLFW pone el bus real en el GUID, y libvirtualhid
    // declara Bluetooth (0x05) en sus tres perfiles de Xbox, por uhid o por
    // uinput. En Windows libvirtualhid los registra para XInput (GUID
    // "xinput", sin vendor) y en macOS el GUID dice 0x03, así que ahí no
    // cambia nada. Y en macOS hace falta: el mismo mando llega con nombre y
    // vendor iguales, pero con los botones en otro orden. Internal y pura para
    // probarla en gpclab.
    internal static bool IsLibVirtualHidXbox(string name, string guid) =>
        BusFromGuid(guid) == BluetoothBus
        && VendorIdFromGuid(guid) == MicrosoftVendorId
        && name.Contains("libvirtualhid", StringComparison.OrdinalIgnoreCase);

    private unsafe GamepadState PollRaw(int jid)
    {
        JoystickInputAction* btnPtr = GLFW.GetJoystickButtonsRaw(jid, out int btnCount);
        float* axsPtr = GLFW.GetJoystickAxesRaw(jid, out int axsCount);

        if (btnPtr == null || axsPtr == null)
        {
            ReleaseGamepad("null pointer from GLFW");
            return GamepadState.Disconnected;
        }

        if (!manualSelection && pollsSinceConnect < PhantomGuardPolls)
        {
            pollsSinceConnect++;
            if (AxesLookPinned(axsPtr, axsCount)) pinnedPollsSinceConnect++;
            if (pollsSinceConnect >= PhantomGuardPolls
                && pinnedPollsSinceConnect == pollsSinceConnect)
            {
                logger.Notification(
                    $"GamepadCompanion: \"{DeviceName}\" held its sticks at the extreme " +
                    $"for {PhantomGuardPolls} polls straight ({FormatAxes(axsPtr, axsCount)}) " +
                    $"— treating it as a phantom device and rescanning. " +
                    $"Use .gpdevice if this is really your gamepad.");
                ReleaseGamepad("sticks pinned since connect");
                return GamepadState.Disconnected;
            }
        }

        DetectLayout(jid, axsPtr, axsCount, btnCount, DeviceName ?? string.Empty);

        ushort bits = ReadFaceButtons(btnPtr, btnCount);

        // D-pad: axes 6 (X) y 7 (Y) en xpad moderno, o hat 0 como fallback.
        if (axsCount >= 8)
        {
            float dpadX = axsPtr[6];
            float dpadY = axsPtr[7];
            if (dpadY < -DpadThreshold) bits |= (ushort)(1 << (int)GamepadButton.DPadUp);
            if (dpadY >  DpadThreshold) bits |= (ushort)(1 << (int)GamepadButton.DPadDown);
            if (dpadX < -DpadThreshold) bits |= (ushort)(1 << (int)GamepadButton.DPadLeft);
            if (dpadX >  DpadThreshold) bits |= (ushort)(1 << (int)GamepadButton.DPadRight);
        }
        else
        {
            JoystickHats* hatPtr = GLFW.GetJoystickHatsRaw(jid, out int hatCount);
            if (hatPtr != null && hatCount > 0)
            {
                JoystickHats hat = hatPtr[0];
                if ((hat & JoystickHats.Up)    != 0) bits |= (ushort)(1 << (int)GamepadButton.DPadUp);
                if ((hat & JoystickHats.Right) != 0) bits |= (ushort)(1 << (int)GamepadButton.DPadRight);
                if ((hat & JoystickHats.Down)  != 0) bits |= (ushort)(1 << (int)GamepadButton.DPadDown);
                if ((hat & JoystickHats.Left)  != 0) bits |= (ushort)(1 << (int)GamepadButton.DPadLeft);
            }
        }

        // Sticks: Y se invierte para que arriba sea +1 (xpad reporta arriba=-1).
        // Índices según layout detectado.
        int idxLT, idxRT, idxRX, idxRY;
        switch (layout)
        {
            case AxisLayout.Ds4Amazon:
                idxLT = 3; idxRT = 4; idxRX = 2; idxRY = 5;
                break;
            case AxisLayout.SonyDs:
                idxLT = 2; idxRT = 5; idxRX = 3; idxRY = 4;
                break;
            case AxisLayout.LibVirtualHidXbox:
                // Botones de Xbox por BT, pero ejes de xpad: no va con XboxBtHid.
                idxLT = 2; idxRT = 5; idxRX = 3; idxRY = 4;
                break;
            case AxisLayout.WinXInput:
                idxLT = 4; idxRT = 5; idxRX = 2; idxRY = 3;
                break;
            case AxisLayout.XboxBtHid:
                // Xbox por BT reporta los triggers al revés que WinXInput: el
                // trigger físico DERECHO cae en a4 y el IZQUIERDO en a5. En
                // v1.5.0 se asumió el orden de WinXInput (LT=a4, RT=a5) y salían
                // intercambiados in-game (RT interactuaba, LT rompía). Confirmado
                // por GingeeMaestro comparando contra el layout USB (xpad).
                idxLT = 5; idxRT = 4; idxRX = 2; idxRY = 3;
                break;
            case AxisLayout.XdGamepad:
                // Sin trigger axes — se leen de los botones b6/b7 abajo.
                idxLT = -1; idxRT = -1; idxRX = 2; idxRY = 3;
                break;
            default: // Xpad
                idxLT = 2; idxRT = 5; idxRX = 3; idxRY = 4;
                break;
        }

        float leftX  =  axsPtr[0];
        float leftY  = -axsPtr[1];
        float rightX =  axsPtr[idxRX];
        float rightY = -axsPtr[idxRY];

        float leftT, rightT;
        if (layout == AxisLayout.XdGamepad)
        {
            // Triggers digitales: lleno o vacío, sin curva analógica.
            leftT  = (6 < btnCount && btnPtr[6] != JoystickInputAction.Release) ? 1f : 0f;
            rightT = (7 < btnCount && btnPtr[7] != JoystickInputAction.Release) ? 1f : 0f;
        }
        else
        {
            if (axsPtr[idxLT] < -0.05f) ltRangeSigned = true;
            if (axsPtr[idxRT] < -0.05f) rtRangeSigned = true;
            leftT  = NormalizeTrigger(axsPtr[idxLT], ltRangeSigned);
            rightT = NormalizeTrigger(axsPtr[idxRT], rtRangeSigned);
        }

        return new GamepadState(bits, leftX, leftY, rightX, rightY, leftT, rightT);
    }

    // Heurística sticky: una vez detectado, no vuelve a Unknown hasta desconexión.
    // Orden de chequeo (priorizamos signals más específicos):
    //   1. Nombre matchea X-D GamePad / SHANWAN → XdGamepad. Necesario por
    //      nombre porque tiene solo 4 axes (no hay firma de ejes que sirva).
    //   2. Nombre matchea GameSir/Chicken Run Y el GUID trae el vendor de Sony
    //      → SonyDs. Es el atajo para el Cyclone 2 en modo PS4 por USB, donde
    //      el nombre trae al fabricante; por Bluetooth el nombre es genérico y
    //      lo agarra el paso 7. Lo único que agrega sobre el paso 7 es el
    //      orden: va antes de las firmas de ejes, así un stick a fondo al
    //      conectar no lo manda a otro layout. Sin el vendor no corre: un
    //      GameSir de Xbox también se llama GameSir y es xpad puro (ver
    //      IsGameSirInPs4Mode).
    //   3. Nombre con "libvirtualhid" + vendor Microsoft + bus Bluetooth →
    //      LibVirtualHidXbox (solo Linux, ver IsLibVirtualHidXbox).
    //      Por nombre porque en los ejes es igual a un DualShock en Linux (la
    //      forma del paso 7 se lo quedaba), y antes de las firmas de ejes para
    //      que un stick a fondo al conectar no lo mande a otro layout.
    //   4. a3 Y a4 ambos < -0.9 al primer poll → Ds4Amazon. Los dos triggers
    //      están signed en posiciones 3/4 y en reposo reportan -1.
    //   5. Lo mismo que 6 pero con btnCount >= 15 → XboxBtHid.
    //   6. a4 < -0.9 pero a3 NO < -0.9 al primer poll → WinXInput. Solo LT
    //      está signed a -1 (RY=a3 está en 0 al reposo). El check de a3 alto
    //      excluye Ds4Amazon (donde a3 también está en -1).
    //   7. Vendor Sony en el GUID, o la forma del DualShock en Linux: 6 axes
    //      con triggers signed en a2/a5 (igual que xpad) pero 13 botones
    //      reales en vez de 11. Va DESPUÉS de Ds4Amazon a propósito: ese
    //      clon también se hace pasar por Sony, y se distingue solo por los
    //      ejes (triggers en a3/a4 en vez de a2/a5).
    //   8. Default → Xpad. Logueamos los ejes para diagnóstico de layouts
    //      futuros que caigan acá sin firma conocida.
    private unsafe void DetectLayout(int jid, float* axsPtr, int axsCount, int btnCount,
                                     string deviceName)
    {
        if (layout != AxisLayout.Unknown) return;

        string axesDump = FormatAxes(axsPtr, axsCount);

        if (IsXdGamepadName(deviceName))
        {
            layout = AxisLayout.XdGamepad;
            logger.Notification(
                $"GamepadCompanion: detected XdGamepad layout by name " +
                $"(btnCount={btnCount}, axes={axesDump})");
            return;
        }

        if (IsGameSirInPs4Mode(deviceName, deviceGuid))
        {
            layout = AxisLayout.SonyDs;
            ltRangeSigned = true;
            rtRangeSigned = true;
            logger.Notification(
                $"GamepadCompanion: detected SonyDs layout by name + " +
                $"vendor 0x{VendorId:X4} " +
                $"(btnCount={btnCount}, axes={axesDump})");
            return;
        }

        if (IsLibVirtualHidXbox(deviceName, deviceGuid))
        {
            layout = AxisLayout.LibVirtualHidXbox;
            ltRangeSigned = true;
            rtRangeSigned = true;
            logger.Notification(
                $"GamepadCompanion: detected LibVirtualHidXbox layout by name + " +
                $"Bluetooth bus + vendor 0x{VendorId:X4} " +
                $"(btnCount={btnCount}, axes={axesDump})");
            return;
        }

        if (axsCount > 4
            && axsPtr[3] < Ds4LayoutThreshold
            && axsPtr[4] < Ds4LayoutThreshold)
        {
            layout = AxisLayout.Ds4Amazon;
            ltRangeSigned = true;
            rtRangeSigned = true;
            logger.Notification(
                $"GamepadCompanion: detected Ds4Amazon layout by signed triggers " +
                $"(btnCount={btnCount}, axes={axesDump})");
            return;
        }

        if (axsCount > 5
            && axsPtr[4] < Ds4LayoutThreshold
            && axsPtr[3] >= Ds4LayoutThreshold
            && btnCount >= XboxBtHidMinButtons)
        {
            layout = AxisLayout.XboxBtHid;
            ltRangeSigned = true;
            rtRangeSigned = true;
            logger.Notification(
                $"GamepadCompanion: detected XboxBtHid layout by signed trigger at a4 " +
                $"+ btnCount>={XboxBtHidMinButtons} " +
                $"(btnCount={btnCount}, axes={axesDump})");
            return;
        }

        if (axsCount > 5
            && axsPtr[4] < Ds4LayoutThreshold
            && axsPtr[3] >= Ds4LayoutThreshold)
        {
            layout = AxisLayout.WinXInput;
            ltRangeSigned = true;
            rtRangeSigned = true;
            logger.Notification(
                $"GamepadCompanion: detected WinXInput layout by signed LT at a4 " +
                $"(btnCount={btnCount}, axes={axesDump})");
            return;
        }

        // GLFW agrega 4 botones sintéticos por cada hat, así que para comparar
        // contra el conteo real del device hay que descontarlos.
        _ = GLFW.GetJoystickHatsRaw(jid, out int hatCount);
        int realButtons = btnCount - 4 * Math.Max(0, hatCount);
        string guid = GLFW.GetJoystickGUID(jid) ?? string.Empty;
        int vendor = VendorIdFromGuid(guid);
        bool sonyVendor = vendor == SonyVendorId;
        bool sonyShape = axsCount > 5
                         && realButtons >= SonyDsMinRealButtons
                         && axsPtr[2] < Ds4LayoutThreshold
                         && axsPtr[5] < Ds4LayoutThreshold;
        if (sonyVendor || sonyShape)
        {
            layout = AxisLayout.SonyDs;
            ltRangeSigned = true;
            rtRangeSigned = true;
            logger.Notification(
                $"GamepadCompanion: detected SonyDs layout by " +
                $"{(sonyVendor ? $"vendor 0x{vendor:X4} in guid={guid}" : "DualShock button shape")} " +
                $"(btnCount={btnCount}, hats={hatCount}, realButtons={realButtons}, " +
                $"axes={axesDump})");
            return;
        }

        layout = AxisLayout.Xpad;
        logger.Notification(
            $"GamepadCompanion: detected Xpad layout (default fallback) " +
            $"(btnCount={btnCount}, hats={hatCount}, realButtons={realButtons}, " +
            $"guid={guid}, axes={axesDump})");
    }

    // El GUID que da GLFW es el de SDL: 16 bytes en hex, con el vendor USB
    // little-endian en los bytes 4-5 (o sea los chars 8..11). "0500 0000
    // 4c05 0000 c405 ..." → vendor 0x054C (Sony), product 0x05C4 (DS4).
    private static int VendorIdFromGuid(string guid)
    {
        if (guid.Length < 12) return 0;
        return TryHexByte(guid, 10, out int hi) && TryHexByte(guid, 8, out int lo)
            ? (hi << 8) | lo
            : 0;
    }

    // El bus va en los bytes 0-1, también little-endian: "0500..." = 0x0005,
    // Bluetooth. Solo en Linux es el bus de verdad (GLFW lo saca de evdev). En
    // macOS y en DirectInput GLFW escribe 0x03, salvo que el device no tenga
    // vendor/product: ahí arma el GUID con "0500" y el nombre, así que el
    // vendor sale de letras y no coincide. En XInput el GUID arranca con
    // "xinput" en ASCII.
    private static int BusFromGuid(string guid)
    {
        if (guid.Length < 4) return 0;
        return TryHexByte(guid, 2, out int hi) && TryHexByte(guid, 0, out int lo)
            ? (hi << 8) | lo
            : 0;
    }

    private static bool TryHexByte(string s, int at, out int value) =>
        int.TryParse(s.AsSpan(at, 2),
                     System.Globalization.NumberStyles.HexNumber,
                     System.Globalization.CultureInfo.InvariantCulture,
                     out value);

    private static unsafe string FormatAxes(float* axsPtr, int axsCount)
    {
        var sb = new System.Text.StringBuilder(axsCount * 8 + 2);
        sb.Append('[');
        for (int i = 0; i < axsCount; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                            "a{0}={1:+0.00;-0.00;0.00}", i, axsPtr[i]);
        }
        sb.Append(']');
        return sb.ToString();
    }

    private unsafe ushort ReadFaceButtons(JoystickInputAction* btnPtr, int btnCount)
    {
        ushort bits = 0;
        int[]? map = layout switch
        {
            AxisLayout.Ds4Amazon  => Ds4AmazonButtonMap,
            AxisLayout.SonyDs     => SonyDsButtonMap,
            AxisLayout.WinXInput  => WinXInputButtonMap,
            AxisLayout.XdGamepad  => XdGamepadButtonMap,
            AxisLayout.XboxBtHid  => XboxBtHidButtonMap,
            AxisLayout.LibVirtualHidXbox => XboxBtHidButtonMap,
            _                     => null,
        };

        if (map is not null)
        {
            for (int bit = 0; bit < map.Length; bit++)
            {
                int raw = map[bit];
                if (raw >= 0 && raw < btnCount
                    && btnPtr[raw] != JoystickInputAction.Release)
                    bits |= (ushort)(1 << bit);
            }
        }
        else
        {
            int btns = Math.Min(btnCount, 11);
            for (int i = 0; i < btns; i++)
                if (btnPtr[i] != JoystickInputAction.Release) bits |= (ushort)(1 << i);
        }
        return bits;
    }

    private static float NormalizeTrigger(float raw, bool signedRange)
    {
        // signedRange = false: el dispositivo reporta [0, 1] con reposo en 0.
        //                      Pasamos directo (clamped por seguridad).
        // signedRange = true:  reporta [-1, +1] con reposo en -1.
        //                      Reescalamos a [0, 1] con (raw+1)/2.
        if (signedRange) return (raw + 1f) * 0.5f;
        return raw < 0f ? 0f : (raw > 1f ? 1f : raw);
    }

    public unsafe float[] GetRawAxesSnapshot()
    {
        if (joystickId is not int jid || !GLFW.JoystickPresent(jid))
            return Array.Empty<float>();
        float* p = GLFW.GetJoystickAxesRaw(jid, out int count);
        if (p == null) return Array.Empty<float>();
        var result = new float[count];
        for (int i = 0; i < count; i++) result[i] = p[i];
        return result;
    }

    public unsafe byte[] GetRawButtonsSnapshot()
    {
        if (joystickId is not int jid || !GLFW.JoystickPresent(jid))
            return Array.Empty<byte>();
        JoystickInputAction* p = GLFW.GetJoystickButtonsRaw(jid, out int count);
        if (p == null) return Array.Empty<byte>();
        var result = new byte[count];
        for (int i = 0; i < count; i++)
            result[i] = (byte)(p[i] != JoystickInputAction.Release ? 1 : 0);
        return result;
    }

    public unsafe IReadOnlyList<GamepadDeviceInfo> ScanDevices()
    {
        var found = new List<GamepadDeviceInfo>();
        for (int jid = 0; jid < MaxJoysticks; jid++)
        {
            if (!GLFW.JoystickPresent(jid)) continue;
            string name = GLFW.GetJoystickName(jid) ?? "<unknown>";
            _ = GLFW.GetJoystickButtonsRaw(jid, out int btnCount);
            float* axsPtr = GLFW.GetJoystickAxesRaw(jid, out int axsCount);
            _ = GLFW.GetJoystickHatsRaw(jid, out int hatCount);
            string? reject = RejectReason(name, btnCount, axsCount, axsPtr);
            found.Add(new GamepadDeviceInfo(jid, name, btnCount, axsCount, hatCount,
                                            reject is null, reject, jid == joystickId));
        }
        return found;
    }

    public bool SelectDevice(int jid)
    {
        if (jid < 0 || jid >= MaxJoysticks || !GLFW.JoystickPresent(jid)) return false;
        string name = GLFW.GetJoystickName(jid) ?? "<unknown>";
        if (joystickId.HasValue) ReleaseGamepad("switching device");
        PreferredDeviceName = name;
        AcceptGamepad(jid, name, "manual selection", manual: true);
        return true;
    }

    public void ResetSelection()
    {
        PreferredDeviceName = null;
        if (joystickId.HasValue) ReleaseGamepad("selection reset");
    }

    private void ReleaseGamepad(string reason)
    {
        if (joystickId is int jid)
            logger.Notification($"GamepadCompanion: gamepad jid={jid} released ({reason})");
        joystickId = null;
        DeviceName = null;
        VendorId = 0;
        deviceGuid = string.Empty;
        pollsWithoutGamepad = 0;
        ltRangeSigned = false;
        rtRangeSigned = false;
        layout = AxisLayout.Unknown;
        manualSelection = false;
        pollsSinceConnect = 0;
        pinnedPollsSinceConnect = 0;
    }

    private unsafe void LogDiagnosticScan(string label)
    {
        bool foundAny = false;
        for (int jid = 0; jid < MaxJoysticks; jid++)
        {
            if (!GLFW.JoystickPresent(jid)) continue;
            foundAny = true;
            string name = GLFW.GetJoystickName(jid) ?? "<null>";
            string guid = GLFW.GetJoystickGUID(jid) ?? "<null>";
            _ = GLFW.GetJoystickButtonsRaw(jid, out int btnCount);
            float* axsPtr = GLFW.GetJoystickAxesRaw(jid, out int axsCount);
            _ = GLFW.GetJoystickHatsRaw(jid, out int hatCount);
            string verdict = jid == joystickId
                ? "SELECTED"
                : RejectReason(name, btnCount, axsCount, axsPtr) ?? "eligible";
            logger.Notification(
                $"GamepadCompanion: {label} jid={jid} name=\"{name}\" guid={guid} " +
                $"buttons={btnCount} axes={axsCount} hats={hatCount} — {verdict}");
        }
        if (!foundAny)
            logger.Notification($"GamepadCompanion: {label} found no joysticks present");
    }

    private void OnGlfwError(ErrorCode error, string description)
    {
        logger.Warning($"GamepadCompanion: GLFW error {error}: {description}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ReleaseGamepad("provider disposed");
    }
}
