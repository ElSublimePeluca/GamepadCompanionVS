using System;
using System.Collections.Generic;
using GamepadCompanion.Input;

namespace GamepadCompanion.Lab;

// Los mapas de botones de los layouts, contra SDL_GameControllerDB.
//
// El mod lee el joystick crudo y trae sus propios mapas, pero la referencia de
// qué botón crudo es cuál sigue siendo SDL (es la base que GLFW lleva adentro
// para su API de gamepad). Hasta 1.15.0 el mapa de Ds4Amazon (DirectInput en
// Windows) traía Guide, L3 y R3 en raw 10, 11 y 12: el orden de evdev del
// driver Sony de LINUX, copiado de SonyDs. En Windows esos tres están en
// 12, 10 y 11, así que con un DualShock 4 el botón PS agachaba (llegaba como
// R3, el toggle de Shift), R3 corría y L3 no hacía nada. Reportado por Discord
// con un DS4 v2 (054C:09CC) en Windows; nunca se había probado más que la cara
// del mando.
//
// Las líneas de abajo son las de SDL_GameControllerDB tal cual (master, oct
// 2026). Se comparan los 11 botones que el mod mapea, en el orden de
// GamepadButton.
internal static class PadMapTests
{
    private static int failures;

    private static readonly string[] SdlNames =
    {
        "a", "b", "x", "y", "leftshoulder", "rightshoulder",
        "back", "start", "guide", "leftstick", "rightstick",
    };

    // DualShock 4 v2 en Windows, DirectInput. El mando del reporte.
    private const string Ds4Windows =
        "030000004c050000cc09000000000000,PS4 Controller,a:b1,b:b2,back:b8,dpdown:h0.4," +
        "dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b12,leftshoulder:b4,leftstick:b10," +
        "lefttrigger:a3,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b11,righttrigger:a4," +
        "rightx:a2,righty:a5,start:b9,touchpad:b13,x:b0,y:b3,platform:Windows,";

    // El mismo mando en Linux con el driver Sony del kernel (hid-playstation).
    private const string Ds4LinuxSonyDriver =
        "050000004c050000cc09000000810000,PS4 Controller,a:b0,b:b1,back:b8,dpdown:h0.4," +
        "dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11," +
        "lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5," +
        "rightx:a3,righty:a4,start:b9,x:b3,y:b2,platform:Linux,";

    // Xbox Series por Bluetooth en Linux (hid-generic). Es también el GUID
    // exacto del mando virtual de Sunshine con libvirtualhid, que copia
    // VID/PID/versión del real. Los ejes de esta línea son los del mando real
    // (rightx:a2, lefttrigger:a5); el virtual los trae en el orden de xpad, y
    // por eso tiene layout propio aunque comparta los botones.
    private const string XboxSeriesBtLinux =
        "050000005e040000130b000013050000,Xbox Series Controller,a:b0,b:b1,back:b10," +
        "dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b12,leftshoulder:b6," +
        "leftstick:b13,lefttrigger:a5,leftx:a0,lefty:a1,misc1:b15,rightshoulder:b7," +
        "rightstick:b14,righttrigger:a4,rightx:a2,righty:a3,start:b11,x:b3,y:b4," +
        "platform:Linux,";

    public static int Run()
    {
        Console.WriteLine("\n  mapas de botones contra SDL_GameControllerDB");

        Expect("Ds4Amazon = DS4 en Windows (DirectInput)",
               GlfwGamepadProvider.Ds4AmazonButtonMap, Ds4Windows);
        Expect("SonyDs = DS4 en Linux con el driver Sony",
               GlfwGamepadProvider.SonyDsButtonMap, Ds4LinuxSonyDriver);
        Expect("XboxBtHid = Xbox Series por BT en Linux (y el virtual de Sunshine)",
               GlfwGamepadProvider.XboxBtHidButtonMap, XboxSeriesBtLinux);

        // Sunshine desde la Deck (6-dic): el virtual de libvirtualhid caía en
        // SonyDs por la forma, y Start corría, Y pasaba el hotbar y LB/RB/L3/R3
        // no hacían nada. Nombres y GUIDs: los de los perfiles de la librería
        // (el del Series, tal cual salió en el log).
        const string series = "Sunshine (libvirtualhid) X-Box Series Controller";
        Check("el Series de libvirtualhid en Linux es LibVirtualHidXbox",
              GlfwGamepadProvider.IsLibVirtualHidXbox(series, "050000005e040000130b000013050000"));
        Check("el 360 de libvirtualhid (uinput, 045E:028E por BT) también: mismos huecos",
              GlfwGamepadProvider.IsLibVirtualHidXbox(
                  "Sunshine (libvirtualhid) X-Box 360 Controller", "050000005e0400008e02000014010000"));
        // En Linux el PS4 de libvirtualhid se llama "Wireless Controller"; acá
        // va con el nombre de la librería para probar que lo saca el vendor.
        Check("un perfil de libvirtualhid con vendor de Sony (el PS4) no",
              !GlfwGamepadProvider.IsLibVirtualHidXbox(
                  "Sunshine (libvirtualhid) PS4 Controller", "050000004c050000c405000000010000"));
        Check("el genérico de libvirtualhid (1209:0001, orden de xpad) no",
              !GlfwGamepadProvider.IsLibVirtualHidXbox(
                  "Sunshine (libvirtualhid) Generic Controller", "03000000091200000100000001000000"));
        Check("un Xbox Series de verdad por BT no (ese entra por ejes a XboxBtHid)",
              !GlfwGamepadProvider.IsLibVirtualHidXbox(
                  "Xbox Wireless Controller", "050000005e040000130b000013050000"));
        Check("en Windows no cambia nada: XInput no trae vendor en el GUID",
              !GlfwGamepadProvider.IsLibVirtualHidXbox(series, "78696e70757401000000000000000000"));
        Check("en macOS tampoco: ahí GLFW escribe bus 0x03 (y los botones vienen en otro orden)",
              !GlfwGamepadProvider.IsLibVirtualHidXbox(series, "030000005e040000130b000013050000"));
        Check("con GUID vacío o corto no explota y da que no",
              !GlfwGamepadProvider.IsLibVirtualHidXbox(series, "") &&
              !GlfwGamepadProvider.IsLibVirtualHidXbox(series, "05"));

        // GameSir G7 Pro en Linux (reporte en ModDB, 13-dic): el driver xpad lo
        // nombra por tabla, y hasta 1.17.1 alcanzaba con que el nombre dijera
        // GameSir para leerlo como SonyDs. Es un mando de Xbox: X e Y salían
        // cruzados, Back y Start no hacían nada, el botón Xbox hacía de Back,
        // L3 de Start y R3 de Guide, y la cruceta hacia arriba o a la derecha
        // apretaba además L3 o R3. Ahora el nombre vale solo con el vendor de
        // Sony al lado, que es lo que tiene el Cyclone 2 en modo PS4. El G7 Pro
        // y el otro HID del Cyclone 2 salen de logs reales; el resto, de
        // SDL_GameControllerDB o como se aclara.
        const string chickenRun = "Guangzhou Chicken Run Network Technology Co., Ltd.";
        Check("el G7 Pro del reporte (xpad, vendor de GameSir) no es un GameSir en modo PS4",
              !GlfwGamepadProvider.IsGameSirInPs4Mode(
                  "GameSir G7 Pro", "03000000373500009c10000043010000"));
        Check("el T4 Kaleid, otro que xpad nombra por tabla, tampoco (GUID de SDL)",
              !GlfwGamepadProvider.IsGameSirInPs4Mode(
                  "GameSir T4 Kaleid", "03000000373500000410000044010000"));
        // Del Cyclone 2 en modo PS4 consta el nombre y el vendor 0x054C; el
        // resto del GUID es el de un DualShock 4 v2 por USB. La regla solo lee
        // el vendor.
        Check("el Cyclone 2 en modo PS4 sí: nombre del fabricante + vendor de Sony",
              GlfwGamepadProvider.IsGameSirInPs4Mode(
                  chickenRun + " Wireless Controller", "030000004c050000cc09000011810000"));
        Check("el otro HID del Cyclone 2 (mismo fabricante en el nombre, vendor de GameSir) no",
              !GlfwGamepadProvider.IsGameSirInPs4Mode(
                  chickenRun + " GameSir-Cyclone 2", "03000000373500007505000011010000"));
        Check("un DualShock de verdad no entra por el nombre (va por vendor, después de los ejes)",
              !GlfwGamepadProvider.IsGameSirInPs4Mode(
                  "Sony Interactive Entertainment Wireless Controller",
                  "030000004c050000cc09000011810000"));
        Check("con GUID vacío o corto no explota y da que no",
              !GlfwGamepadProvider.IsGameSirInPs4Mode("GameSir G7 Pro", "") &&
              !GlfwGamepadProvider.IsGameSirInPs4Mode("GameSir G7 Pro", "0300"));

        // El síntoma del reporte, botón por botón.
        var ds4 = GlfwGamepadProvider.Ds4AmazonButtonMap;
        Check("DS4 en Windows: PS (raw 12) es Guide y no R3, o sea que no agacha",
              ds4[(int)GamepadButton.Guide] == 12 &&
              ds4[(int)GamepadButton.RightStick] != 12);
        Check("DS4 en Windows: L3 físico (raw 10) es L3, R3 físico (raw 11) es R3",
              ds4[(int)GamepadButton.LeftStick] == 10 &&
              ds4[(int)GamepadButton.RightStick] == 11);

        return failures;
    }

    private static void Expect(string what, int[] map, string sdlLine)
    {
        var sdl = Parse(sdlLine);
        var diffs = new List<string>();
        for (int i = 0; i < SdlNames.Length; i++)
        {
            int want = sdl.TryGetValue(SdlNames[i], out int raw) ? raw : -1;
            if (map[i] != want)
                diffs.Add($"{(GamepadButton)i}: el mod lee raw {map[i]}, SDL dice {want}");
        }
        bool ok = map.Length == SdlNames.Length && diffs.Count == 0;
        if (!ok) failures++;
        Console.WriteLine($"    [{(ok ? "ok" : "NO")}] {what}");
        foreach (string d in diffs) Console.WriteLine("           " + d);
    }

    // "a:b1" → a = 1. Sólo botones: los ejes y el hat no son de estos mapas.
    private static Dictionary<string, int> Parse(string line)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string part in line.Split(','))
        {
            int colon = part.IndexOf(':');
            if (colon < 0 || colon + 1 >= part.Length || part[colon + 1] != 'b') continue;
            if (int.TryParse(part.AsSpan(colon + 2), out int raw))
                result[part[..colon]] = raw;
        }
        return result;
    }

    private static void Check(string what, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine($"    [{(ok ? "ok" : "NO")}] {what}");
    }
}
