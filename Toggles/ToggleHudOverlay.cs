using System;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace GamepadCompanion.Toggles;

// HUD overlay con indicadores ("CORRER", "AGACHARSE", "PRECISIÓN") en la esquina
// superior derecha. Color dorado cuando el toggle correspondiente está
// activo, gris atenuado cuando inactivo, paréntesis cuando está prendido pero
// en suspenso (GUI abierta, mouse suelto, mando desconectado o focus perdido).
// Se reconstruye solo cuando cambia el estado, no cada frame.
//
// Con un menú abierto (y el mando conectado) las dos primeras líneas pasan a
// ser "CTRL-CLIC" y "SHIFT-CLIC": es lo que hacen L3/R3 ahí (ToggleManager), y
// correr/agacharse no se pueden tocar hasta cerrarlo.
//
// Si el minimap vanilla está pinneado en esa misma esquina, el overlay se
// corre justo debajo suyo (issue #6: se encimaban). Ver MinimapAnchor.
public sealed class ToggleHudOverlay : HudElement
{
    private static readonly double[] ColorActive    = { 1.0, 0.84, 0.20, 1.0 };
    private static readonly double[] ColorInactive  = { 0.55, 0.55, 0.55, 0.85 };
    private static readonly double[] ColorSuspended = { 0.55, 0.55, 0.55, 0.55 };

    // 124 y no 110: con los nombres de acción en vez de "CTRL"/"SHIFT", el peor
    // caso pasó a ser "(AGACHARSE)" con los paréntesis del estado suspendido, que
    // mide 102. Los textos se miden con `gpclab labels`; si tocás uno, corrélo.
    private const double OverlayW  = 124;
    private const double RowH      = 24;
    private const double RowGap    = 2;
    private const double OverlayH  = 3 * RowH + 2 * RowGap;

    // Posición cuando la esquina está libre (la de toda la vida).
    private const double FreeX = -16;
    private const double FreeY = 12;
    // Aire entre el borde inferior del minimap y la primera línea.
    private const double MinimapGap = 6;

    // Cada cuánto releemos la geometría del minimap. Es una pasada por
    // OpenedGuis: barata, pero no hace falta hacerla 60 veces por segundo —
    // el minimap solo se mueve cuando el usuario toca settings o F6.
    private const float ProbeInterval = 0.25f;

    private readonly ToggleManager toggles;
    private readonly MinimapAnchor minimap;

    // Lo que se está mostrando. Se recompone sólo cuando cambia.
    //   MenuRows: las dos primeras líneas son CTRL-CLIC/SHIFT-CLIC (un menú, con
    //             el mando inyectando) y no CORRER/AGACHARSE.
    //   *Parked:  ese toggle está prendido pero ahora no se proyecta (un menú, el
    //             mouse suelto, el mando desconectado): va entre paréntesis.
    private readonly record struct View(
        bool MenuRows,
        bool Ctrl, bool CtrlParked,
        bool Shift, bool ShiftParked,
        bool Precision, bool Suspended);

    private View last;

    private double anchorX = FreeX;
    private double anchorY = FreeY;
    // Arranca vencido: en el constructor el minimap todavía no compuso sus
    // bounds, así que queremos medir en el primer frame y no 250ms después.
    private float probeAccum = ProbeInterval;

    public override double DrawOrder => 0.2;
    public override EnumDialogType DialogType => EnumDialogType.HUD;
    public override string ToggleKeyCombinationCode => null!;

    // Crítico: el HUD nunca debe consumir eventos del mouse. Si los recibe, el
    // engine los marca como "handled" y los clicks del mouse físico no llegan
    // al gameplay (donde se procesan via OnMouseDownRaw → InWorldMouseState).
    // Combinado con el bound chiquito de Compose, esto asegura que el overlay
    // sea visualmente presente pero transparente al input.
    public override bool ShouldReceiveMouseEvents() => false;
    public override bool ShouldReceiveKeyboardEvents() => false;

    public ToggleHudOverlay(ICoreClientAPI capi, ToggleManager toggles) : base(capi)
    {
        this.toggles = toggles;
        minimap = new MinimapAnchor(capi);
        RefreshAnchor();
        last = Current();
        Compose(last);
        TryOpen();
    }

    private View Current()
    {
        // CTRL-CLIC y SHIFT-CLIC sólo con el mando inyectando: sin mando L3/R3 no
        // existen, y a quien juega con teclado le cambiaría el HUD en cada menú
        // para nada.
        bool menuRows = toggles.InMenu && toggles.Injecting;
        bool ctrl  = menuRows ? toggles.MenuCtrl  : toggles.CtrlActive;
        bool shift = menuRows ? toggles.MenuShift : toggles.ShiftActive;
        // Paréntesis = prendido pero sin proyectarse. Las líneas del menú no los
        // llevan nunca: si se muestran, es que el mando inyecta y entonces lo
        // prendido se proyecta.
        return new View(menuRows,
                        ctrl,  ctrl  && !toggles.ProjectedCtrl,
                        shift, shift && !toggles.ProjectedShift,
                        toggles.PrecisionActive, toggles.Suspended);
    }

    // Devuelve true si el ancla se movió lo suficiente como para justificar
    // un recompose.
    private bool RefreshAnchor()
    {
        double? minimapBottom = minimap.RightTopBottomEdge();

        // Debajo del minimap alineamos los bordes derechos usando el mismo
        // padding a pantalla que usa vanilla para pinnearlo, así las dos
        // cajas quedan a plomo.
        double x = minimapBottom is null ? FreeX : -GuiStyle.DialogToScreenPadding;
        double y = minimapBottom is null ? FreeY : minimapBottom.Value + MinimapGap;

        if (Math.Abs(x - anchorX) < 0.5 && Math.Abs(y - anchorY) < 0.5) return false;

        anchorX = x;
        anchorY = y;
        return true;
    }

    private void Compose(View v)
    {
        // En un menú, las dos primeras líneas son los modificadores del clic: lo
        // que dicen es lo que va a hacer el próximo clic. Los nombres son los del
        // juego en Ajustes > Controles ("Shift-click", "Ctrl-click"), por lo
        // mismo que CORRER y AGACHARSE.
        string ctrlName  = Lang.Get(v.MenuRows ? "gamepadcompanion:hud-ctrl-click"
                                               : "gamepadcompanion:hud-sprint");
        string shiftName = Lang.Get(v.MenuRows ? "gamepadcompanion:hud-shift-click"
                                               : "gamepadcompanion:hud-sneak");

        // Bounds locales al dialog (no al screen), para que el dialog sea
        // chiquito y solo cubra el área de los labels. Evita que el overlay
        // se reporte ocupando toda la pantalla aunque visualmente sea minúsculo.
        // PRECISIÓN necesita un poco más de ancho que CTRL/SHIFT.
        var ctrlBounds      = ElementBounds.Fixed(0, 0 * (RowH + RowGap), OverlayW, RowH);
        var shiftBounds     = ElementBounds.Fixed(0, 1 * (RowH + RowGap), OverlayW, RowH);
        var precisionBounds = ElementBounds.Fixed(0, 2 * (RowH + RowGap), OverlayW, RowH);

        var dialogBounds = ElementBounds
            .Fixed(EnumDialogArea.RightTop, anchorX, anchorY, OverlayW, OverlayH)
            .WithChildren(ctrlBounds, shiftBounds, precisionBounds);

        SingleComposer = capi.Gui
            .CreateCompo("gpcompanion-toggles", dialogBounds)
            // Se nombra la ACCIÓN, no la tecla. Para quien juega con mando, "CTRL"
            // no quiere decir nada: el botón es R3/L3 y lo que hace es correr o
            // agacharse. Las palabras son las que usa el propio juego en Ajustes >
            // Controles para `sprint` y `sneak`, así que coinciden con lo que el
            // jugador ya vio ahí.
            //
            // Se pierde algo y conviene tenerlo presente: en el mundo estos toggles
            // son también el modificador de los clicks (agacharse = shift-click
            // para apilar, correr = ctrl-click para colocar), y el nombre de la
            // acción no lo sugiere. El README lo explica. En los menús sí se
            // nombra el modificador, porque ahí no hay otra cosa.
            .AddStaticText(LabelFor(ctrlName, v.Ctrl, v.CtrlParked),
                           FontFor(v.Ctrl, v.CtrlParked),
                           EnumTextOrientation.Right,
                           ctrlBounds)
            .AddStaticText(LabelFor(shiftName, v.Shift, v.ShiftParked),
                           FontFor(v.Shift, v.ShiftParked),
                           EnumTextOrientation.Right,
                           shiftBounds)
            .AddStaticText(LabelFor(Lang.Get("gamepadcompanion:hud-precision"),
                                    v.Precision, v.Suspended),
                           FontFor(v.Precision, v.Suspended),
                           EnumTextOrientation.Right,
                           precisionBounds)
            .Compose();
    }

    private static string LabelFor(string name, bool active, bool suspended)
    {
        if (suspended && active) return $"({name})";
        return name;
    }

    private static CairoFont FontFor(bool active, bool suspended)
    {
        var font = CairoFont.WhiteSmallText();
        font.Color = !active ? ColorInactive
                   : suspended ? ColorSuspended
                   : ColorActive;
        font.WithStroke(new[] { 0.0, 0.0, 0.0, 0.7 }, 1.5);
        return font;
    }

    public override void OnRenderGUI(float deltaTime)
    {
        var view = Current();

        bool anchorMoved = false;
        probeAccum += deltaTime;
        if (probeAccum >= ProbeInterval)
        {
            probeAccum = 0;
            anchorMoved = RefreshAnchor();
        }

        if (anchorMoved || view != last)
        {
            last = view;
            Compose(view);
        }

        base.OnRenderGUI(deltaTime);
    }
}
