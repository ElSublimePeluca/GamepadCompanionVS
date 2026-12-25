# gpclab — banco de pruebas offline

Herramienta de desarrollo de GamepadCompanion. **No forma parte del mod**: `tools/` está
excluida de la compilación en `GamepadCompanion.csproj`, así que nada de esto entra al DLL
ni al zip del release.

Existe por una razón concreta: sólo una de las dos máquinas de desarrollo corre el juego, y
cada pregunta de píxeles ("¿entra `LT` en el cuadrado a GUIScale 0.5?") costaba un reinicio
completo del cliente. Acá se contesta en dos segundos, sin abrir el juego.

## Requisitos

El juego **extraído**. No hace falta que sea jugable ni que esté instalado: alcanza con el
tarball desempaquetado, porque lo único que se usa son los DLL y la carpeta de fuentes.

```
export VINTAGE_STORY=/ruta/a/vintagestory      # el directorio que contiene VintagestoryAPI.dll
```

Si la variable no está, se prueban `%APPDATA%/Vintagestory` y `~/.local/share/vintagestory`.
Si no aparece por ningún lado, la herramienta aborta con un mensaje — nunca sigue con
valores inventados.

## Comandos

```
dotnet run --project tools/gpclab -- apicheck [--update]
dotnet run --project tools/gpclab -- selftest
dotnet run --project tools/gpclab -- labels
dotnet run --project tools/gpclab -- boxes
dotnet run --project tools/gpclab -- render [salida.png]
dotnet run --project tools/gpclab -- wheel [salida.png] [--scale=N] [--profile]
```

### `apicheck`

Vuelca por reflection las firmas del engine de las que dependen los glifos (los seams de
Harmony, los campos que se leen, los valores de los que salen las cuentas de píxeles) y el
cursor virtual (los privados de los que salen los destinos del D-pad, y el campo de OpenTK
del que ImGui toma los clics), más el tipo `GuiDialogHandbook` que el mod reconoce por nombre
para abrir el teclado virtual con el manual, y las compara contra `apisurface.baseline.txt`,
que está commiteado. Sale con código ≠ 0 si algo cambió.

**Correlo el día que actualizás el juego, antes de abrir el IDE.** Si algo cambió, es un
error el día correcto en vez de un issue de un usuario tres semanas después. Cuando el
cambio esté entendido y el código ajustado, actualizá el baseline en el mismo commit:

```
dotnet run --project tools/gpclab -- apicheck --update
```

Lo que **no** puede ver, y por eso el mod igual chequea en runtime: que el JIT inlinee un
método en el call site del engine, que otro mod le ponga un prefix con `return false`, o que
el cuerpo de un método cambie sin cambiar la firma.

### `selftest`

Pruebas de regresión del propio mod que no necesitan el juego abierto. Cubren caminos que
nadie ejercita a mano y que ya costaron bugs reales:

- **Round-trip de bindings a JSON.** El switch de serialización estaba duplicado en
  `SlotBindings` y en `ButtonBindings`; la copia de la rueda nunca aprendió `"holdkey"`, así
  que un "mantener tecla" asignado a un slot se **borraba** al guardar. Y no degradaba a tap:
  `HoldKeyAction` no hereda de `KeyPressAction`, así que no lo agarraba ninguna otra rama.
- **Recuperación de una config corrupta.** Sólo corre cuando el JSON ya está roto — o sea
  nunca durante el desarrollo — y si falla, el `ModLoader` saca al mod de `enabledSystems` y
  el gamepad entero queda muerto con un renglón en el log.
- **A dónde salta el D-pad con un diálogo abierto** (issue #9). Con la geometría medida en la
  captura del reporte: la salida del crafteo que el paso fijo de 52 px no alcanzaba, el cruce
  entre la grilla y el inventario, el cono que evita saltar a la mochila 600 px más abajo, un
  campo de texto ancho y la fila del selector de recetas. Lo que no se prueba acá es de qué
  elementos salen los destinos (`CursorTargets`): eso necesita diálogos compuestos de verdad.
- **A y RT son un mismo clic en los diálogos.** Apretarlos en cualquier orden tiene que dar un
  solo MouseDown y un solo MouseUp, y con un binding en A sólo clickea RT. También la regla con
  la que ese clic se refleja en los botones de OpenTK para los menús de ImGui: se suelta sólo
  lo propio y nunca un botón físico apretado.
- **Los dos presets de botones y la migración.** Que una instalación nueva arranque con el
  layout nuevo, que a quien ya tenía config se le respete el clásico y se le pregunte, que un
  valor desconocido en el JSON no lo deje en un layout inventado, y —lo que más importa— que
  cambiar de preset, en cualquier sentido, no le pise ni le borre un binding propio. Incluye
  que los glifos de los hints sigan al preset solos, porque salen de la acción efectiva y no
  de una tabla paralela — también los de la rueda, que hasta 1.14.0 decían LB en el preset
  nuevo, donde LB cambia de slot del hotbar.
- **El DPad y la rueda con un menú abierto.** Con un menú abierto el DPad sólo mueve el
  cursor: no corre su default ni lo que le haya asignado el usuario (un "mantener Z" en DPad ↓
  hacía zoom al bajar por el inventario), sin cortar una tecla que venía apretada de antes. Y
  la rueda del preset nuevo, que vive en DPad ↑: un toque es del cursor y mantenerlo 0,4 s la
  abre, también si el menú se cierra en el medio de la espera, pero nunca con el teclado
  virtual abierto ni desde un botón que ya venía apretado.
- **Mantener un botón repite.** Los tiempos (el toque, otra a los 0,4 s y después una cada
  0,12 s, con tope por frame largo), compartidos por el hotbar y el DPad en los menús y en el
  teclado virtual. Que DPad ↑ no repita en un menú cuando es la rueda (mantenerlo la abre), y
  que nada se ponga a repetir solo desde un botón que venía apretado de antes: hasta 1.16.0,
  cerrar un menú con DPad ← apretado en la clásica recorría el hotbar sin que nadie apretara.
  El hotbar se cuenta con un `capi` falso que anota cada `World` que se le pide, porque
  `DispatchProxy` no puede imitar `IClientPlayer`.
- **L3/R3 con un menú abierto.** Son Ctrl-clic y Shift-clic aparte de correr/agacharse:
  arrancan apagados en cada menú, se tiran al cerrarlo, no cambian lo del mundo, y agacharse
  prendido no convierte los clics del inventario en Shift+clic.
- **El salto de A no se dispara al cerrarse un diálogo.** Varios diálogos del juego cierran en
  el MouseDOWN (`GuiDialogToolMode`, el selector de recetas del knapping), así que el frame
  siguiente encontraba A todavía apretada y con permiso de saltar: elegir un modo de
  herramienta hacía saltar al personaje. Hace falta soltar A y volver a apretarla, y mantenerla
  en el mundo tiene que seguir saltando.
- **El teclado virtual con el manual.** Se abre sólo si el manual lo abrió el mando (no la H
  del teclado físico) y en la página de búsqueda (no en la de un ítem), un tick después, porque
  antes el manual todavía no se dibujó; se cierra con el manual sólo si lo abrimos nosotros, y
  un teclado que el usuario reabrió a mano no se toca. Y el flag `ignoreNextKeyPress` que deja
  colgado abrir el manual o el chat desde el mando, que se comía la primera letra: se apaga el
  que se prendió durante el tick, y el que ya estaba de antes no.
- **Los mapas de botones contra SDL_GameControllerDB.** Hasta 1.15.0 el layout de
  DirectInput (Windows) tenía L3, R3 y PS corridos, copiados del orden de Linux: con un DualShock
  4 el botón PS agachaba. Se comparan los dos mapas con las líneas de SDL del DS4 v2, y el de
  XboxBtHid con la del Xbox Series por Bluetooth, que es también el GUID del mando virtual de
  Sunshine (libvirtualhid). De ese último se prueba además la detección: entra el de Linux, y no
  entran ni los perfiles de PlayStation y genérico de la misma librería, ni el mismo mando con un
  GUID de Windows o de macOS. Y la regla del nombre de GameSir, que hasta 1.17.1 mandaba a SonyDs
  a cualquier mando que se llamara así: un G7 Pro, que es un mando de Xbox que el driver xpad
  nombra por tabla, quedaba con media botonera corrida. Ahora hace falta además el vendor de
  Sony, que es lo que trae el Cyclone 2 en modo PS4: entra ese, y no entran el G7 Pro, el T4
  Kaleid ni el otro HID del Cyclone 2.
- **Ningún label de la rueda sale de su sector.** Hasta 1.17.2 un label largo (los nombres de
  hotkeys de vanilla llegan a 65 caracteres) se apilaba encima del slot de abajo. Se acomodan
  labels de todo tipo — defaults, los más largos de vanilla en tres idiomas, un composite, una
  palabra de 50 letras, CJK, emoji — en los 12 slots a cuatro GUIScale, y cada línea se
  verifica contra su sector mirando las esquinas, con la medición real de Cairo y sin pasar
  por el cálculo de intervalos con el que se acomodó. Lo mismo para el label del centro. El
  partido en líneas se prueba aparte con una medición de ancho fijo, para que el resultado no
  dependa de la fuente de la máquina. Y que cada sector esté donde `ComputeSlot` elige ese
  slot: si se desfasan, se ve resaltado uno y se ejecuta otro.

Sale con código ≠ 0 si algo falla. Corre en la laptop, sin el juego instalado.

### `labels`

Dos tablas:

- La de **glifos**: `(control, familia) → etiqueta`, con el ancho en píxeles de cada una a la
  tipografía del cartel. Sirve para elegir una etiqueta nueva sin adivinar.
- La de **textos del diálogo del mod**, medidos contra la caja que les toca **en los tres
  idiomas** y a GUIScale 1.0 y 1.5, leyendo los JSON de `assets/gamepadcompanion/lang/`.

- El **alto del diálogo de disposición**, que crece con su texto: se miden los cuatro párrafos
  con la tipografía real en los tres idiomas y a GUIScale 1.0/1.25/1.5, y el alto lo calcula
  `LayoutPromptDialog.Measure`, la misma función que corre en el juego. El techo es una pantalla
  de 768 de alto.

La segunda existe porque los botones de VS se agrandan solos para que el label entre en una
línea y nadie los clippea, así que un label largo se dibuja fuera del panel, flotando sobre el
mundo (fue el issue #7). Y la barra de tabs no reparte el ancho: si la suma de los cuatro
labels pasa el interior del diálogo, aparecen flechitas de scroll. La primera corrida ya
encontró una línea de estado en castellano que medía 580 px en una caja de 448.

### `boxes`

Mide las tres cajas de ícono que llaman al mismo delegate, cada una con su tipografía, en
GUIScale 0.5 / 1.0 / 1.5, y dice para cada etiqueta candidata si entra o por cuántos píxeles
se pasa. Es el número que decide cómo se dimensiona la cápsula cuadrada.

Las tres cajas no son la misma, y ahí está la trampa:

| llamador | caja | fuente de la línea |
|---|---|---|
| cartel del bloque mirado | `scaled(30)` | 20 |
| hint del ítem en mano (`HudHotbar`) | `scaled(25)` | 16 |
| tag `<icon>` del tutorial | `scaled(18)` ó `scaled(15)` | 18 / 15 |

### `render`

Dibuja líneas del cartel en un PNG, con la tipografía, el contorno y el padding reales, sobre
cielo claro y sobre cueva oscura, a los tres GUIScale. Usa `HotkeyComponent.DrawHotkey` y
`IconUtil.DrawIcon` **del engine** y el painter **del mod**
(`Glyphs/MouseIconOverride.TryDrawSquareCapsule`), no reimplementaciones: un port a mano se
desincroniza en silencio con el próximo update, que es justo lo que esta herramienta existe
para evitar. Esa fidelidad ya se pagó sola — la primera corrida salió con la fuente por
defecto de Cairo, de 10 px, porque `TextDrawUtil.DrawTextLine` dibuja con la fuente que tenga
puesta el `Context` y no con la del `CairoFont` que recibe.

### `wheel`

La rueda de antes y la de ahora, lado a lado, en un PNG: la de ahora con una carga de labels
reales (defaults y los nombres de hotkeys de vanilla más largos, en es-419 y en ruso), con un
slot resaltado y sin ninguno. La nueva la dibuja `Gui/WheelPainter.Draw`, el mismo método que
llama `RadialMenuDialog`; la vieja se reconstruye con las mismas llamadas del engine que hacía
su composer (`AutobreakAndDrawMultilineTextAt`, que es lo que corre `GuiElementStaticText`),
así que el encimado que se ve es el que había en el juego. La textura de fondo es la de los
diálogos (`soil.png` con `MulAlpha(64)`), armada con el `BitmapExternal` del juego.

Imprime además lo que cuesta acomodar los labels sin la memoria de `WheelPainter` (es lo que
paga la primera apertura) y cuánto ancho le da cada sector a una, dos y tres líneas, que es el
número a mirar antes de tocar `OuterRadius` o el tamaño de la fuente. `--profile` desglosa el
costo por label.

## Las tres trampas que ya están resueltas acá

1. **Los DLL se leen del `VINTAGE_STORY` vivo**, no de una copia en `bin/`. Por eso las
   `<Reference>` van con `<Private>false</Private>` y hay un `AssemblyResolve` en
   `Program.cs`. Con una copia local, `apicheck` podría pasar contra los DLL viejos justo el
   día que el juego se actualizó — el único día en que `apicheck` importa.

2. **La fuente.** `GuiStyle.StandardFontName` es `"sans-serif"`, o sea que la resuelve
   fontconfig. El juego se lanza con `FONTCONFIG_FILE=$VINTAGE_STORY/fonts.conf` y con el
   directorio de trabajo en la carpeta del juego (`Properties/launchSettings.json`), y ese
   `fonts.conf` declara la carpeta de fuentes con una ruta **relativa**. Sin las dos cosas,
   Cairo mide con el `sans-serif` del sistema y devuelve números plausibles y equivocados,
   que es peor que no tener harness. `gpclab` replica las dos, e imprime una **huella de la
   fuente** en cada corrida: si no coincide con la de la medición anterior, los números no
   son comparables.

   Detalle de .NET que hace falta saber: `Environment.SetEnvironmentVariable` escribe una
   copia manejada del entorno y **no** llama al `setenv()` de libc, así que fontconfig —
   que es nativo — no se enteraría. Hay que pisarlo por P/Invoke.

3. **Cairo nativo.** `cairo-sharp` declara sus `DllImport` con el nombre de Windows
   (`libcairo-2`); el juego resuelve eso en su propio arranque, que acá no existe. `gpclab`
   registra su propio `DllImportResolver` que mapea a `libcairo.so.2`.

## Pendiente

- Nada pendiente por ahora. El self-test de los parches de Harmony no vive acá sino en el mod
  (`Glyphs/GlyphPatcher.cs`), porque necesita el engine cargado: atraviesa el call site real
  construyendo un `HotkeyComponent` y pidiéndole la textura.
