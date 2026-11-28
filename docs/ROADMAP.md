# VoiceFlow — roadmap por sesiones

Estado de partida (2026-11-26): dictado local con Whisper `small-q5_1` + Vulkan, transcripción
incremental por pausas, corrección IA con perfiles **Standard / Faithful / Clarity / Minimal**,
vocabulario personal, journal opt-in (`transcripts.log`), indicador compacto 112×28 y atajo
`Ctrl+Alt+Z`.

Objetivo: superar a Typeless en lo que sí podemos ganar — **audio local, contexto de Windows,
control y transparencia** — sin intentar empatar en plataformas ni en “preguntar cualquier cosa”.

## Prioridad acordada

| # | Mejora | Por qué primero |
| --- | --- | --- |
| 1 | **Editar texto seleccionado por voz** | Es la brecha funcional más grande: convierte el dictado en editor. |
| 2 | **Perfiles por aplicación** | WhatsApp/Outlook/VS Code no quieren el mismo tono; ya conocemos la app destino. |
| 3 | **Push-to-talk + doble pulsación configurable** | Cambia el hábito de uso; requiere refactor del atajo global. |
| 4 | **Cambio de idea** | “No, mejor dicho…” debe quedarse solo con la versión final. Es casi solo prompt. |

Orden recomendado: 1 → 2 → 3 → 4. El 4 es pequeño y puede colarse al final del sprint 1 si sobra
tiempo, pero no mezclar dos sprints en una sesión.

---

## Contexto compartido (va incluido en cada prompt)

- Repo: raíz de este proyecto.
- App: VoiceFlow, bandeja de Windows, WinForms/Win32, .NET 10, MSIX de desarrollo.
- SDK local: `& "$env:USERPROFILE\.dotnet\dotnet.exe"`.
- Build: `& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release`
- Tests: `& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release`
- Paquete y reinicio:
  1. `Get-Process VoiceFlow.App -ErrorAction SilentlyContinue | Stop-Process -Force`
  2. `powershell -ExecutionPolicy Bypass -File build\Package.ps1 -Configuration Release`
  3. `Add-AppxPackage -Register artifacts\package\layout\AppxManifest.xml`
  4. `Start-Process "shell:AppsFolder\$((Get-AppxPackage -Name VoiceFlow).PackageFamilyName)!App"`
- Reglas de producto que **no** se pueden romper:
  - El audio nunca sale del PC; solo se envía texto al proveedor configurado.
  - No se guarda audio; el journal de transcripciones es opt-in.
  - Si la IA falla, se conserva el texto crudo (en dictado); en edición de selección, **no se toca**
    el texto original.
  - No dictar ni pegar en ventanas sin destino seguro.
  - Mantener el tono natural: no borrar conectores (“o sea”, “pues”, “bueno”) ni cambiar tiempos
    verbales.
- Documentación a actualizar: `README.md`, `docs/ARCHITECTURE.md`, `docs/TROUBLESHOOTING.md`.
- Al terminar cada sesión: tests verdes, MSIX regenerado, app reiniciada y un resumen con archivos
  tocados, decisiones, medidas de latencia y riesgos.

---

## Sprint 1 — Editar texto seleccionado por voz

> Estado (2026-11-27): implementado. 161 tests verdes, MSIX regenerado y app reiniciada.
>
> Revisión de producto (2026-11-27): se eliminó el segundo atajo. **Un único atajo inteligente**
> detecta si hay texto seleccionado: con selección aplica la instrucción hablada al texto; sin
> selección dicta. La grabación empieza **inmediatamente** y la comprobación de selección corre en
> paralelo; el modo se decide al parar, así no hay espera antes del micrófono. Las referencias a
> `EditHotkey`/`Ctrl+Alt+E` del texto original de este sprint son históricas; la implementación
> vigente está en `README.md` y `docs/ARCHITECTURE.md`. Presupuesto de la comprobación: ~1,2 s (UIA
> hasta ~800 ms, resto Ctrl+Insert), pero ya no bloquea el inicio de la grabación.

### Objetivo

Seleccionar texto en cualquier aplicación, pulsar `Ctrl+Alt+E`, decir una instrucción (“hazlo más
corto”, “más formal”, “en inglés”, “quita repeticiones”) y que el texto seleccionado sea sustituido
por el resultado. Es el salto de dictado a editor.

### UX

- Atajo nuevo configurable, por defecto `Ctrl+Alt+E`.
- Si no hay texto seleccionado: aviso claro (“Selecciona texto antes de editar”) y nada se modifica.
- Escape cancela y deja la selección intacta.
- El indicador se reutiliza: escuchando → onda; procesando → pulso; hecho → check.
- Si la ventana de destino cambió mientras se procesaba: **no pegar**; dejar el resultado en el
  portapapeles y avisar.
- Si la IA está desactivada o no hay proveedor: explicar que la edición por voz necesita IA y no
  tocar la selección.
- La primera vez, avisar de que el texto seleccionado se envía al proveedor configurado (solo
  texto; el audio sigue local).

### Diseño técnico

1. **Captura de la selección**
   - Preferido: UI Automation `TextPattern.GetSelection()` sobre el control con foco.
   - Fallback: copiar con `Ctrl+Insert` (no `Ctrl+C`, para no mandar SIGINT en terminales), leer el
     portapapeles y restaurarlo al final.
   - Si el portapapeles no cambia en ~800 ms, tratar como “sin selección”.
2. **Grabación de la instrucción**
   - Reutilizar `ISpeechRecognizerFactory` y el pipeline de Whisper (16 kHz, incremental).
   - La instrucción es corta; el presupuesto de parada puede ser menor (p. ej. 60 s).
3. **Petición al modelo**
   - Nuevo prompt de sistema en `TextEnhancementProfiles` (p. ej. `SelectionEditPrompt`):
     aplicar la instrucción al texto; devolver **solo** el texto editado; conservar hechos, nombres,
     números y tono; no añadir notas; si la instrucción pide traducir, traducir; si es ambigua,
     hacer el cambio mínimo útil.
   - `PromptComposer.CreateSelectionEdit(selectedText, instruction, language, vocabulary)`.
   - Un `EnhancementRequest` normal para reutilizar proveedores, timeouts y journal.
4. **Sustitución**
   - Verificar que la ventana en primer plano sigue siendo la misma (`ITargetWindowProvider`).
   - Pegar el resultado con el inyector existente; la selección sigue activa tras copiar, así que el
     pegado la reemplaza.
   - Restaurar el portapapeles original (el que había antes de copiar la selección).
5. **Orquestación**
   - Nuevo `SelectionEditController` en `VoiceFlow.Core` (no meterlo en `DictationController`).
   - Estados propios o reutilizar `DictationState` para el indicador.
   - Un `SelectionEditResult` con `Success`, `Message`, `ReplacedText`.
6. **Journal**
   - Añadir `Kind` a `TranscriptEntry` (`"dictation"` / `"selection-edit"`).
   - En selección: registrar texto seleccionado, instrucción, petición, respuesta, app y tiempos.
7. **Ajustes**
   - `GeneralSettings.EditHotkey` (por defecto `Ctrl+Alt+E`), normalizado con `HotkeyFormat`.
   - UI en **Settings → General** con el mismo editor de atajos o un campo equivalente.
   - Registrar el atajo en `AppHost` con `Win32HotkeyService`; conflicto → aviso en bandeja.

### Archivos previsibles

- `src/VoiceFlow.Core/Pipeline/SelectionEditController.cs` (nuevo)
- `src/VoiceFlow.Core/Ai/TextEnhancementProfiles.cs` (`SelectionEditPrompt`)
- `src/VoiceFlow.Core/Ai/PromptComposer.cs`
- `src/VoiceFlow.Core/Settings/AppSettings.cs` (`EditHotkey`)
- `src/VoiceFlow.Core/Diagnostics/TranscriptJournal.cs` (`Kind`)
- `src/VoiceFlow.Windows/` (captura de selección / portapapeles, si hace falta)
- `src/VoiceFlow.App/AppHost.cs` (segundo atajo, orquestación, bandeja)
- `src/VoiceFlow.App/UI/SettingsForm.cs`
- Tests: `tests/VoiceFlow.Core.Tests/SelectionEditTests.cs`, `tests/VoiceFlow.AI.Tests/PromptAndChunkingTests.cs`

### Tests y aceptación

- Prompt: incluye selección e instrucción, prohíbe notas y explica la traducción.
- Sin selección → error y cero pegado.
- IA desactivada → error y cero pegado.
- Respuesta vacía / timeout → selección intacta y mensaje.
- Ventana cambiada → no pega, copia al portapapeles.
- Camino feliz con dobles: se pega el texto del modelo en la ventana correcta.
- Journal registra `selection-edit` con los textos.
- Prueba manual en Notepad, Teams y Outlook. En terminal, comprobar que no se envía `Ctrl+C`.

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 1 del
roadmap docs/ROADMAP.md: editar texto seleccionado por voz.

Contexto: VoiceFlow es una app de bandeja WinForms/Win32 en .NET 10. Dictado local con Whisper
(16 kHz, incremental), corrección IA opcional, perfiles en TextEnhancementProfiles, journal opt-in
en TranscriptJournal, indicador en IndicatorForm. Usa el SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: seleccionar texto en cualquier app, pulsar Ctrl+Alt+E, decir una instrucción (“hazlo más
corto”, “más formal”, “en inglés”, “quita repeticiones”) y sustituir la selección por el resultado.

Requisitos:
1. Nuevo atajo configurable EditHotkey (por defecto Ctrl+Alt+E), normalizado con HotkeyFormat, UI en
   Settings → General y registro en AppHost con Win32HotkeyService (conflicto → aviso).
2. Captura de selección: preferir UI Automation TextPattern.GetSelection(); fallback copiar con
   Ctrl+Insert (NO Ctrl+C, para no interrumpir terminales), leer el portapapeles y restaurarlo.
   Sin selección en ~800 ms → aviso “Selecciona texto antes de editar” y no tocar nada.
3. Nuevo SelectionEditController en Core, separado de DictationController: captura → graba la
   instrucción con el recognizer existente → llama al enhancer con un prompt de edición →
   verifica que la ventana destino sigue siendo la misma → pega el resultado → restaura el
   portapapeles.
4. Prompt SelectionEditPrompt en TextEnhancementProfiles: aplica la instrucción al texto, devuelve
   SOLO el texto editado, conserva hechos/nombres/números/tono, no añade notas, traduce si se pide,
   cambio mínimo si es ambiguo. PromptComposer.CreateSelectionEdit(selectedText, instruction,
   language, vocabulary).
5. Si la IA está desactivada, falla, tarda o devuelve vacío: no tocar la selección; mensaje claro.
   Si la ventana cambió: no pegar; copiar el resultado al portapapeles y avisar.
6. Journal: añade Kind a TranscriptEntry ("dictation"/"selection-edit") y registra selección,
   instrucción, petición, respuesta, app y tiempos.
7. Reutiliza el indicador (escuchando → onda, procesando → pulso, hecho → check). Escape cancela sin
   tocar la selección.
8. Reglas: el audio nunca sale del PC; solo texto al proveedor configurado; no guardar audio; no
   romper el fallback crudo del dictado; mantener el tono natural (no borrar “o sea”, “pues”,
   “bueno”).

Tests: prompt, sin selección, IA desactivada, respuesta vacía/timeout, ventana cambiada, camino
feliz con dobles, journal con Kind. Documenta en README, ARCHITECTURE y TROUBLESHOOTING (apps que
bloquean copiar, terminales). Al terminar: tests verdes, MSIX regenerado, app reiniciada y resumen
con archivos, decisiones, latencias y riesgos.
````

---

## Sprint 2 — Perfiles por aplicación

> Estado (2026-11-27): implementado. 176 tests verdes, MSIX regenerado y app reiniciada.
> `AppProfileResolver` resuelve el perfil por proceso (sin `.exe`, sin distinguir mayúsculas) y
> `SettingsDefaults.Normalize` limpia, valida, deduplica y limita a 50 reglas. La UI está en
> Settings → AI correction. La edición de selección sigue usando siempre `selection-edit`.

### Objetivo

Que el mismo dictado se corrija distinto según la app destino: chat, email, documento o código. Ya
tenemos el proceso destino en `DictationSession.Target.ProcessName`. Las reglas se aplican **solo al
dictado**; la edición de selección sigue usando siempre el perfil `selection-edit`.

### UX

- **Settings → AI → Reglas por aplicación**: lista de reglas `proceso → perfil`.
- Botón “Añadir la app actual” no es fiable desde Ajustes; en su lugar, campo de proceso con
  ejemplos y botones de presets:
  - Chats (WhatsApp.Root, ms-teams, slack, Discord, Telegram) → **Clarity**.
  - Email (OUTLOOK, thunderbird) → **Clarity** (o Standard, a elección).
  - Código/terminal (Code, WindowsTerminal, powershell, cmd) → **Minimal**.
- Regla por defecto: el perfil global de `Ai.ProfileId`.
- Coincidencia por nombre de proceso, sin `.exe`, sin distinguir mayúsculas.
- Mostrar en el journal la app y el perfil resuelto.

### Diseño técnico

1. `AppProfileRule(string Process, string ProfileId)` en `AiSettings.AppProfiles`.
2. `AppProfileResolver.Resolve(processName, defaultProfileId)` en Core, puro y testeable.
3. `SettingsDefaults.Normalize`: limpiar procesos (trim, minúsculas, quitar `.exe`), perfiles
   válidos con `TextEnhancementProfiles.Get`, deduplicar, máximo 50 reglas.
4. `DictationController.EnhanceAndInsertAsync`: resolver el perfil con
   `session.Target?.ProcessName`; usar ese perfil en `PromptComposer.Create` y en el journal.
   `SelectionEditController` no consulta estas reglas: la edición de selección usa siempre
   `TextEnhancementProfiles.SelectionEdit`.
5. UI: lista simple (ListView/DataGridView) con añadir/eliminar y presets. Guardar con el resto.
6. No tocar el idioma por app en este sprint.

### Tests y aceptación

- Resolver: coincidencia exacta, con `.exe`, mayúsculas, proceso desconocido → perfil global.
- Normalize: reglas inválidas fuera, duplicados fuera.
- Integración con dobles: el prompt enviado usa el perfil de la regla.
- La edición de selección no cambia de perfil por app (sigue usando `selection-edit`).
- Manual: dictar en WhatsApp y en VS Code y comprobar que el journal muestra perfiles distintos.

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 2 del
roadmap docs/ROADMAP.md: perfiles de corrección por aplicación.

Contexto: VoiceFlow es una app de bandeja WinForms/Win32 en .NET 10. El dictado pasa por
DictationController; la app destino se conoce en DictationSession.Target.ProcessName. Los perfiles
están en TextEnhancementProfiles y se eligen con Ai.ProfileId. El journal registra perfil y app.
SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: que el perfil de corrección se elija según la app donde se dicta.

Requisitos:
1. AppProfileRule(Process, ProfileId) en AiSettings.AppProfiles; AppProfileResolver.Resolve(
   processName, defaultProfileId) en Core: coincidencia por proceso sin .exe, sin distinguir
   mayúsculas; sin regla → perfil global.
2. SettingsDefaults.Normalize: trim, minúsculas, quitar .exe, validar ProfileId con
   TextEnhancementProfiles.Get, deduplicar, máximo 50 reglas.
3. DictationController: resolver el perfil con session.Target?.ProcessName y usarlo en
   PromptComposer.Create y en el journal (registra app y perfil resuelto). La edición de selección
   NO cambia: sigue usando siempre el perfil selection-edit.
4. UI Settings → AI: lista de reglas proceso → perfil, añadir/eliminar, presets para Chats
   (WhatsApp.Root, ms-teams, slack, Discord, Telegram → Clarity), Email (OUTLOOK, thunderbird →
   Clarity) y Código/terminal (Code, WindowsTerminal, powershell, cmd → Minimal).
5. No cambiar idioma por app en este sprint.
6. Reglas: no romper el dictado sin destino (Target null → perfil global); audio local; journal
   opt-in; mantener el tono natural.

Tests: resolver exacto/.exe/mayúsculas/desconocido, normalización de reglas inválidas y duplicadas,
integración con dobles comprobando el perfil del prompt. Documenta en README/ARCHITECTURE.
Al terminar: tests verdes, MSIX regenerado, app reiniciada y resumen con archivos, decisiones y
riesgos.
````

---

## Sprint 3 — Push-to-talk + doble pulsación configurable

> Estado (2026-11-27): implementado. 201 tests verdes, MSIX regenerado y app reiniciada.
> `GlobalHotkeyHook` usa `WH_KEYBOARD_LL`, detecta el gesto exacto (incluida `Ctrl+<` /
> `VK_OEM_102`), ignora autorrepetición y eventos inyectados, y suprime solo los eventos del atajo.
> `HotkeyGestureStateMachine` (Core, puro) cubre Toggle, Hold y HoldOrDoubleTap; una pulsación corta
> en HoldOrDoubleTap se descarta al vencer la ventana de doble pulsación. Si el hook falla, se vuelve
> a `RegisterHotKey` en Toggle y se avisa en bandeja. La configuración de prueba quedó en
> `HoldOrDoubleTap` (400 ms / 150 ms). Los botones de mouse y macros que emulan el atajo envían
> eventos inyectados: se aceptan y se enrutan en Toggle, filtrando solo las inyecciones propias
> (Ctrl+V/Ctrl+Insert) mediante `dwExtraInfo`.

### Objetivo

Poder mantener el atajo para hablar y soltar para insertar; y dos pulsaciones rápidas para dejar el
dictado “fijo” (manos libres) hasta la siguiente pulsación. Configurable.

Aviso: `RegisterHotKey` solo entrega la pulsación, no el soltar. Hay que pasar a un hook de teclado
de bajo nivel (`WH_KEYBOARD_LL`) para el atajo de dictado. El atajo actual es configurable (hoy
`Ctrl+<`), así que el hook debe aceptar cualquier gesto válido de `HotkeyFormat`, incluida la tecla
OEM.

### Modos

| Modo | Comportamiento |
| --- | --- |
| `Toggle` | Como ahora: pulsar empieza, pulsar para. |
| `Hold` | Mantener para hablar; soltar inserta. |
| `HoldOrDoubleTap` (recomendado) | Mantener = push-to-talk. Dos pulsaciones rápidas (ventana configurable, 200–600 ms, por defecto 400) = sesión fija; la siguiente pulsación la termina. Una pulsación rápida suelta no hace nada. |

### Diseño técnico

1. `HotkeyMode` en `GeneralSettings` (por defecto `Toggle` para no sorprender; la configuración de prueba
   se pondrá en `HoldOrDoubleTap`).
2. `DoubleTapWindowMs` (200–600, por defecto 400) y `MinimumHoldMs` (100–400, por defecto 150).
3. `HotkeyGestureStateMachine` puro: recibe `KeyDown(timestamp)` / `KeyUp(timestamp)` y emite
   `Start`, `Stop`, `Lock`, `Ignore`. Testeable sin Win32.
4. `GlobalHotkeyHook` (Windows): `WH_KEYBOARD_LL`, detecta el gesto exacto (modificadores + tecla),
   ignora autorrepetición, suprime los eventos cuando coinciden para que no lleguen a la app.
   Si el hook falla, volver a `RegisterHotKey` en modo Toggle y avisar.
5. `AppHost`: sustituir el `Pressed` del hotkey de dictado por los eventos del hook. El modo
   inteligente (probe de selección) sigue igual: al empezar a escuchar se lanza el probe. Si se
   suelta mientras el estado es `Initializing`, esperar a que termine la sesión y pararla.
6. UI: **Settings → General** → “Comportamiento del atajo” (Toggle / Hold / Hold + doble pulsación)
   y “Ventana de doble pulsación (ms)”.
7. El hook debe liberarse al salir y al cambiar de atajo.

### Tests y aceptación

- Estado: hold normal, soltar antes de `MinimumHoldMs`, dos pulsaciones dentro de la ventana,
  segunda pulsación fuera de la ventana, autorrepetición, cambio de modificadores.
- Manual: mantener Ctrl+Alt+Z (o el atajo actual) → hablar → soltar → inserta. Doble pulsación →
  sigue escuchando; siguiente pulsación → inserta. Toggle sigue funcionando.
- No romper Enter/Espacio/Escape durante la escucha ni el modo inteligente de selección.

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 3 del
roadmap docs/ROADMAP.md: push-to-talk + doble pulsación configurable.

Contexto: VoiceFlow usa Win32HotkeyService (RegisterHotKey) para el atajo de dictado y solo recibe la
pulsación, no el soltar. El atajo es configurable con HotkeyFormat y ahora mismo el usuario tiene
Ctrl+< (tecla OEM), así que el hook debe aceptar cualquier gesto válido. Existe ListeningKeyHook para
Enter/Espacio/Escape mientras se escucha y el modo inteligente de selección que arranca el probe al
empezar a escuchar. SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: modos Toggle (actual), Hold (mantener para hablar) y HoldOrDoubleTap (mantener = PTT;
dos pulsaciones rápidas = sesión fija hasta la siguiente pulsación). Configurable.

Requisitos:
1. HotkeyMode en GeneralSettings (default Toggle), DoubleTapWindowMs (200–600, default 400),
   MinimumHoldMs (100–400, default 150). Normalizar y UI en Settings → General.
2. HotkeyGestureStateMachine puro con KeyDown/KeyUp + timestamp → Start/Stop/Lock/Ignore. Tests de:
   hold normal, soltar antes del mínimo, doble pulsación dentro/fuera de ventana, autorrepetición,
   modificadores.
3. GlobalHotkeyHook con WH_KEYBOARD_LL: detecta el gesto exacto (cualquier HotkeyFormat, incluida la
   tecla OEM de Ctrl+<), ignora repetición, suprime los eventos cuando coincide. Si falla, volver a
   RegisterHotKey en Toggle y avisar. Liberar el hook al salir y al cambiar de atajo.
4. AppHost: usar el hook para el dictado. El modo inteligente de selección sigue igual: el probe
   arranca al empezar a escuchar. Si se suelta mientras el estado es Initializing, esperar a que la
   sesión esté lista y pararla.
5. No romper Enter/Espacio/Escape durante la escucha, el editor de atajos, el indicador, el journal
   ni el fallback crudo.
6. Audio local; no guardar audio; mantener el tono natural.

Tests: máquina de estados, normalización de ajustes, y que Toggle sigue funcionando. Prueba manual:
mantener el atajo y soltar; doble pulsación para dejar escuchando; siguiente pulsación para insertar.
Al terminar: tests verdes, MSIX regenerado, app reiniciada, configuración de prueba en HoldOrDoubleTap y
resumen con archivos, decisiones, riesgos (antivirus/hooks, apps elevadas, RDP) y cómo probarlo.
````

---

## Sprint 4 — Cambio de idea (“no, mejor dicho…”)

> Estado (2026-11-27): implementado. 205 tests verdes, MSIX regenerado y app reiniciada.
> La regla de autocorrección se añadió a **Clarity** y **Faithful**; **Minimal** no la tiene (y
> Standard tampoco cambió). No hay regex: la decisión sigue en el modelo.
>
> Medición real con `--prompt-check`, proveedor OpenCode Go `glm-5.3-flash`, HTTP 200 y texto
> sintético (sin journal, sin audio). Cada llamada tardó ~0,65–1,3 s:
>
> | Entrada | Clarity | Faithful | Minimal |
> | --- | --- | --- | --- |
> | Voy a ir el lunes, no, mejor dicho, el martes. | Voy a ir el martes. | Voy a ir el martes. | Sin cambios (conserva ambas versiones) |
> | Quiero el informe en PDF, perdón, en Word. | Quiero el informe en Word. | Quiero el informe en Word. | Sin cambios (conserva ambas versiones) |
> | Quedamos a las cinco, no, a las seis. | Quedamos a las seis. | Quedamos a las seis. | Sin cambios (conserva ambas versiones) |
> | No quiero ir el lunes. | No quiero ir el lunes. | No quiero ir el lunes. | — |
> | O sea que al final vamos el martes. | O sea que al final vamos el martes. | O sea que al final vamos el martes. | — |
> | Perdón, llego tarde. | Perdón, llego tarde. | Perdón, llego tarde. | — |
>
> El perfil global de prueba **sigue en `minimal`** y no se ha tocado. Las reglas por app
> (WhatsApp/Teams/Slack/Discord/Telegram/Outlook/Thunderbird → `clarity`) sí aplican la regla al
> dictar en esas apps. Para que sea el comportamiento por defecto en el resto de apps hay que cambiar
> el perfil global a **Clarity**; alternativamente, añadir la regla a Minimal es una decisión de
> producto.

### Objetivo

Cuando el hablante se corrige a mitad de frase, quedarse solo con la versión final y borrar el
intento abandonado.

Ejemplos:

- “Voy a ir el lunes, no, mejor dicho, el martes.” → “Voy a ir el martes.”
- “Quiero el informe en PDF, perdón, en Word.” → “Quiero el informe en Word.”
- “Quedamos a las cinco, no, a las seis.” → “Quedamos a las seis.”

### Diseño

- Añadir una regla explícita al prompt **Clarity** y **Faithful** (no a Minimal):
  “When the speaker corrects themselves with ‘no’, ‘no, mejor dicho’, ‘perdón’, ‘quiero decir’,
  ‘en realidad’, keep only the final version and delete the abandoned words, even mid-sentence.”
- Mantener los conectores naturales (“o sea”, “pues”, “bueno”) y no cambiar tiempos verbales.
- Nada de regex: el modelo entiende mejor las correcciones complejas; una regla determinista podría
  romper frases legítimas con “no”.
- Medir con `--prompt-check` (3 ejemplos) y documentar el resultado real.

### Tests y aceptación

- Test de prompt: la regla existe en Clarity y Faithful, no en Minimal.
- Prueba con proveedor real (journal local): los tres ejemplos devuelven solo la versión final.
- No borrar el “no” cuando es una negación real (“No quiero ir el lunes”).
- No romper “O sea que…” (se conserva).

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 4 del
roadmap docs/ROADMAP.md: cambio de idea (“no, mejor dicho…”).

Contexto: los prompts están en src/VoiceFlow.Core/Ai/TextEnhancementProfiles.cs (Standard, Faithful,
Clarity, Minimal). Clarity es el perfil por defecto. El modo de prueba es
tools/VoiceFlow.Diagnostics --prompt-check <archivo> --model glm-5.3-flash con VF_PROFILE.
SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: si el hablante se corrige (“no”, “no, mejor dicho”, “perdón”, “quiero decir”, “en
realidad”), conservar solo la versión final y borrar el intento abandonado.

Requisitos:
1. Añadir la regla a Clarity y Faithful (no a Minimal): conservar la versión final, borrar las
   palabras abandonadas, incluso a mitad de frase.
2. Mantener conectores naturales (“o sea”, “pues”, “bueno”) y no cambiar tiempos verbales.
3. No borrar un “no” que sea negación real.
4. Medir con --prompt-check y el proveedor real (glm-5.3-flash) estos ejemplos:
   - “Voy a ir el lunes, no, mejor dicho, el martes.”
   - “Quiero el informe en PDF, perdón, en Word.”
   - “Quedamos a las cinco, no, a las seis.”
   Documenta los resultados (solo texto sintético).
5. Tests: la regla existe en Clarity y Faithful y no en Minimal; el test de “O sea que” sigue
   pasando.
6. Audio local; no guardar transcripciones salvo journal opt-in.

Al terminar: tests verdes, MSIX regenerado, app reiniciada y resumen con la regla añadida, los
resultados reales y cualquier caso ambiguo.
````

---

## Sprint 5 (backlog 1) — Mezcla español/inglés técnico

> Estado (2026-11-27): implementado. 220 tests verdes, MSIX regenerado y app reiniciada.
> `SpeechSettings.LanguageMode` (`Fixed` / `Mixed` / `Auto`) se normaliza y tiene UI en
> Settings → Speech → *Language handling*. `SpeechVocabulary.BuildPromptTerms` combina la lista
> integrada con `AiSettings.Vocabulary`, filtra frases/valores inválidos, deduplica sin mayúsculas y
> se limita a 60 términos / 600 caracteres. `DictationController` y `SelectionEditController` pasan
> modo y términos por `SpeechSessionOptions`; `WhisperTranscriber` cachea el processor por modelo +
> idioma + modo + hash SHA-256 del prompt y libera el anterior. `Auto` usa `WithLanguageDetection()`.
> Clarity, Faithful y Selection-edit recibieron la regla de conservar términos ingleses sin
> traducirlos ni castellanizarlos. El journal opt-in registra `asr <modo>` y `terms <lista>`, sin audio.
>
> Medición con `--asr-mixed` (frase sintética SAPI, `small-q5_1`, 3 ejecuciones por variante):
>
> | Variante | Términos ingleses | Anclas españolas | Latencia |
> | --- | --- | --- | --- |
> | `es` + prompt genérico | 0/3 | 3/3 | 484–558 ms |
> | `es` + términos (Mixed) | 3/3 | 3/3 | 541–546 ms |
> | `auto` + términos | 3/3 | 3/3 | 702–717 ms |
> | `en` (referencia) | 2/3 | 0/3 | 512–532 ms |
>
> Mixed transcribió literalmente «Voy a hacer commit de los cambios, luego deploy a producción y
> revisamos el QBR el martes»; el prompt genérico produjo «camis», «diploye» y «QVR». Auto también
> conservó los términos pero añadió ~175 ms y puede cambiar de idioma entre grabaciones. **Por
> defecto el producto sigue en `Fixed`**; `Mixed` está disponible para dictado mixto porque la
> medición lo respalda. Limitación: es TTS sintético, no voz humana; falta validarlo con voz real.
> Ver los informes locales generados (no versionados).

### Objetivo

Dictar en español de España con términos técnicos en inglés (“commit”, “deploy”, “pipeline”, “QBR”)
sin que Whisper los deforme, los traduzca o los convierta en palabras españolas. Es el caso real del
usuario y la mejora de precisión con más impacto.

### Por qué ahora

Whisper se fuerza hoy a `es` con un prompt genérico. Los términos ingleses que no están en el
prompt se transcriben fonéticamente (“comit”, “deploy” → “deploi”) o el modelo de corrección los
castellaniza. La app ya tiene un vocabulario personal enorme, pero solo se usa en la petición al
LLM, no en el reconocedor.

### Diseño

1. **Modo de idioma** en `SpeechSettings`:
   - `Fixed` (actual): el idioma configurado, prompt genérico.
   - `Mixed`: fuerza `es` (o el idioma configurado) y añade un prompt con términos ingleses.
   - `Auto`: deja que Whisper detecte el idioma; se medirá y probablemente se descarte para frases
     mixtas.
   - Default `Fixed`; la configuración de prueba se pondrá en `Mixed` solo si la medición lo respalda.
2. **Vocabulario en el prompt de Whisper**:
   - Un filtro puro `SpeechVocabulary.BuildPromptTerms(vocabulary, builtInTerms, maxTerms, maxChars)`
     que conserva términos tipo `commit`, `deploy`, `QBR`, `API`, `mTLS`, descarta frases largas,
     duplica sin distinguir mayúsculas y recorta a un presupuesto (~60 términos / 600 caracteres).
   - Lista integrada de verbos/sustantivos técnicos frecuentes (commit, deploy, merge, push, pull,
     build, release, sprint, backlog, ticket, branch, feature, hotfix, rollback, pipeline, endpoint,
     payload, framework, cache, query, schema, migration, dashboard, roadmap, stakeholder, KPI, OKR,
     QBR, demo, deck, follow-up, onboarding, churn, lead).
   - El prompt final: “Transcribe en español de España. Conserva tal cual los términos técnicos en
     inglés: …”. Sin instrucciones que puedan filtrarse como texto.
3. **Paso del vocabulario al reconocedor**:
   - Añadir `LanguageMode` y `IReadOnlyList<string> Vocabulary` a `SpeechSessionOptions` (o un
     `SpeechRecognitionProfile`), y que `DictationController` los rellene desde
     `settings.Speech.LanguageMode` y `settings.Ai.Vocabulary`.
   - `WhisperSpeechRecognizer` y `WhisperTranscriber` deben aceptar el modo/vocabulario; la clave de
     caché del processor incluye modelo + idioma + modo + hash del prompt, y se libera el processor
     anterior al cambiar.
4. **LLM**: añadir a Clarity/Faithful/SelectionEdit “conserva los términos técnicos en inglés; no
   los traduzcas ni los castellanices”.
5. **UI**: Settings → Speech → “Manejo del idioma” (Fijo / Español + términos ingleses /
   Detección automática), con una nota de que el audio sigue local.
6. **Journal**: registrar el modo de reconocimiento y los términos del prompt (sin audio).

### Medición

- Añadir un modo de diagnóstico `--asr-mixed` (o ampliar `ChunkBenchmark`) que sintetice una frase
  mixta con SAPI y compare:
  1. `es` + prompt genérico;
  2. `es` + prompt con términos;
  3. `auto` (detección);
  4. `en` como referencia.
- Métricas: conserva `commit`, `deploy`, `QBR`; palabras españolas correctas; latencia.
- Documentar que es TTS sintético y no una grabación humana; pedir al usuario una prueba real si
  quiere validarlo con su voz.

### Tests y aceptación

- `SpeechVocabulary`: filtro, límites, duplicados, presupuesto de caracteres.
- Normalización de `LanguageMode` y round-trip de settings.
- Clave de caché distinta por modo/prompt; el processor anterior se libera.
- La frase mixta conserva los tres términos ingleses y no traduce; una frase solo española sigue
  igual de correcta.
- Sin regresión de latencia perceptible (el prompt añade tokens, no cómputo de audio).

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 5 del
roadmap docs/ROADMAP.md: mezcla español/inglés técnico en Whisper.

Contexto: VoiceFlow usa Whisper local (small-q5_1) con el idioma forzado en
WhisperSpeechRecognizer/WhisperTranscriber (NormalizeLanguage → "es"/"en"). El prompt de decoder
actual es genérico (BuildPrompt). El vocabulario personal está en AiSettings.Vocabulary y solo se
usa en la petición al LLM. SpeechSettings está en Core/Settings/AppSettings.cs; SpeechSessionOptions
en Core/Speech/SpeechModels.cs; el recognizer se crea en SpeechRecognizerFactory y el controller en
DictationController. Herramientas: tools/VoiceFlow.Diagnostics (--prompt-check, --chunk-benchmark)
y tests en tests/. SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: dictar en español con términos técnicos en inglés sin que se deformen ni se traduzcan.

Requisitos:
1. SpeechSettings.LanguageMode (Fixed / Mixed / Auto; default Fixed) normalizado. UI en Settings →
   Speech: “Language handling” con los tres modos y una nota de que el audio sigue local.
2. SpeechVocabulary.BuildPromptTerms: lista integrada de términos técnicos (commit, deploy, merge,
   push, pull, build, release, sprint, backlog, ticket, branch, feature, hotfix, rollback, pipeline,
   endpoint, payload, framework, cache, query, schema, migration, dashboard, roadmap, stakeholder,
   KPI, OKR, QBR, demo, deck, follow-up, onboarding, churn, lead) + AiSettings.Vocabulary; filtro de
   términos válidos, deduplicado sin mayúsculas, máximo ~60 términos / 600 caracteres. Tests.
3. Pasar LanguageMode y Vocabulary al reconocedor vía SpeechSessionOptions (o un perfil equivalente)
   desde DictationController. WhisperTranscriber construye el prompt según el modo; la caché del
   processor incluye modelo + idioma + modo + hash del prompt y libera el anterior al cambiar.
   Auto usa WithLanguageDetection; mide y decide si sirve.
4. Mixed: fuerza el idioma configurado y añade “Transcribe en español de España. Conserva tal cual
   los términos técnicos en inglés: …”. Sin prompts que puedan filtrarse como texto.
5. LLM: añade a Clarity, Faithful y SelectionEdit “conserva los términos técnicos en inglés; no los
   traduzcas ni los castellanices”.
6. Journal: registra el modo de reconocimiento y los términos del prompt (sin audio).
7. Mide con un modo de diagnóstico (--asr-mixed o ampliando ChunkBenchmark) una frase sintética
   mixta con SAPI: “Voy a hacer commit de los cambios, luego deploy a producción y revisamos el QBR
   el martes.” Compara es+genérico, es+términos, auto y en. Documenta resultados y limitación (TTS,
   no voz humana). Si Mixed no mejora, dilo y no lo pongas por defecto.

Reglas: el audio nunca sale del PC; no guardar audio; journal opt-in; no romper el dictado actual ni
la selección; mantener el tono natural.

Al terminar: tests verdes, MSIX regenerado, app reiniciada, decisión razonada sobre el modo por
defecto y resumen con archivos, medidas y riesgos.
````

---

## Sprint 6 — Comandos de voz y autoformato (configurable)

> Estado (2026-11-27): implementado. Tests verdes, MSIX regenerado y app reiniciada.
> `VoiceCommandProcessor` (Core, puro) interpreta español e inglés y se aplica solo al dictado,
> antes del LLM; `SelectionEditController` no lo usa. `GeneralSettings.VoiceCommandsEnabled` está
> apagado por defecto y activado en la configuración del equipo de pruebas. Las listas añaden una regla
> explícita a la petición del modelo; sin IA el texto se conserva y se avisa en bandeja. El journal
> opt-in guarda el crudo de Whisper (`whisper`) y el texto formateado (`formatted`).

### Objetivo

Poder dictar órdenes de formato —“punto y aparte”, “nueva línea”, “coma”, “abre paréntesis”, “todo en
mayúsculas”, “lista con viñetas”, “numera esto”— y que el texto salga formateado. Todo detrás de un
interruptor en Settings, apagado por defecto.

### Alcance

- **Puntuación y saltos (determinista, sin IA):**
  - `punto y aparte` → párrafo nuevo (`\n\n`)
  - `punto y seguido` → `. `
  - `punto final` → `.`
  - `nueva línea` / `salto de línea` → `\n`
  - `coma` → `, ` (solo si es un segmento completo)
  - `punto y coma` → `; `
  - `dos puntos` → `: `
  - `abre paréntesis` / `cierra paréntesis` → `(` / `)`
  - `abre comillas` / `cierra comillas` → `«` / `»` (o `"` en inglés)
  - `abre interrogación` / `cierra interrogación` → `¿` / `?`
  - `abre exclamación` / `cierra exclamación` → `¡` / `!`
  - `guion` → `-` (solo si es un segmento completo)
  - `todo en mayúsculas` / `all caps` → mayúsculas todo el texto
  - `todo en minúsculas` → minúsculas
  - `mayúscula` → capitaliza la palabra siguiente (solo segmento completo)
  - Equivalentes en inglés: `new paragraph`, `new line`, `comma`, `period`, `colon`, `semicolon`,
    `open/close parenthesis`, `open/close quotes`, `question mark`, `exclamation mark`, `hyphen`.
- **Listas (con IA):**
  - “lista con viñetas” / “numera esto” / “haz una lista” activan una regla en la petición al LLM
    para estructurar la enumeración. Sin IA, el comando se conserva como texto y se avisa.
- **Seguridad:** las frases de una sola palabra (`coma`, `guion`) solo se aplican si son el segmento
  completo; las de varias palabras se aplican con límites de palabra. Nunca se interpretan dentro de
  una frase normal (“la coma es un signo”).
- **Ajuste:** `GeneralSettings.VoiceCommandsEnabled` (default `false`). UI: **Settings → General**,
  casilla “Enable spoken commands and auto-format”. El usuario lo tendrá activado tras la sesión.
- **Pipeline:** el procesador se aplica al dictado, **no** a la instrucción de edición de selección,
  y antes de la llamada al LLM (para que la corrección preserve la puntuación). El texto crudo de
  Whisper se conserva en el journal; el formateado se registra como resultado.

### Tests y aceptación

- Tabla de comandos español/inglés, con acentos y mayúsculas.
- Falsos positivos: “la coma es un signo”, “un guion largo”, “punto y aparte” dentro de una cita.
- `mayúscula` capitaliza solo la palabra siguiente; `todo en mayúsculas` no rompe acentos.
- El ajuste se guarda, se normaliza y el pipeline lo respeta al activarlo/desactivarlo.
- Listas: con IA activa, “lista con viñetas: manzanas, peras, uvas” sale como lista; con IA apagada
  no se pierde texto.
- Sin regresión: selección por voz, perfiles por app, PTT, Mixed, journal.

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 6 del
roadmap docs/ROADMAP.md: comandos de voz y autoformato configurables.

Contexto: VoiceFlow es una app de bandeja WinForms/Win32 en .NET 10. El dictado pasa por
DictationController; el texto de Whisper se normaliza con TextNormalizer y luego se envía al LLM
(PromptComposer + TextEnhancementProfiles). La edición de selección usa SelectionEditController y no
debe recibir comandos. Los ajustes están en Core/Settings/AppSettings.cs; la UI en
SettingsForm.cs (TabControl, controles manuales). SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: dictar órdenes de formato y que el texto salga formateado, con un interruptor en Settings.

Requisitos:
1. GeneralSettings.VoiceCommandsEnabled (bool, default false), normalizado, UI en Settings → General
   con el texto “Enable spoken commands and auto-format” y una nota de que las listas necesitan IA.
2. Nuevo VoiceCommandProcessor en Core (puro, testeable): español e inglés. Comandos:
   punto y aparte → \n\n; punto y seguido → “. ”; punto final → “.”; nueva línea/salto de línea → \n;
   coma → “, ”; punto y coma → “; ”; dos puntos → “: ”; abre/cierra paréntesis → ( );
   abre/cierra comillas → « » (o " en inglés); abre/cierra interrogación → ¿ ?;
   abre/cierra exclamación → ¡ !; guion → “-”; todo en mayúsculas/minúsculas; mayúscula → capitaliza
   la palabra siguiente. Equivalentes ingleses.
3. Seguridad: las frases de una palabra (coma, guion) solo si son el segmento completo; las de varias
   palabras con límites de palabra. No tocar “la coma es un signo” ni “un guion largo”.
4. Listas con IA: si VoiceCommandsEnabled, añadir a la petición del LLM una regla para formatear
   “lista con viñetas”/“numera esto”/“haz una lista” como lista, sin inventar elementos. Con IA
   apagada, conservar el texto y avisar.
5. Aplicar el procesador en la ruta de dictado antes del LLM; NO en la instrucción de selección. El
   journal conserva el crudo de Whisper y registra el texto formateado como resultado.
6. Tests: tabla de comandos, falsos positivos, mayúsculas, ajuste on/off, listas con IA on/off, y que
   la selección por voz no se ve afectada.
7. Docs: README, TROUBLESHOOTING (qué comandos hay y que las listas requieren IA). Deja el ajuste
   activado en la configuración de prueba al terminar.

Reglas: el audio nunca sale del PC; journal opt-in; no romper perfiles por app, PTT, Mixed, selección
ni el fallback crudo.

Al terminar: tests verdes, MSIX regenerado, app reiniciada y resumen con archivos, comandos
soportados, decisiones y riesgos (falsos positivos).
````

---

## Sprint 7 — Rediseño moderno de Settings

> Estado (2026-11-27): implementado. 274 tests verdes, MSIX regenerado y app reiniciada.
> El `TabControl` se sustituyó por navegación lateral de 220 px y cinco secciones (**General,
> Speech, AI correction, Diagnostics, About**). Tarjetas oscuras (radio 12, borde `#262E38`) sobre
> `#0B0E13`, con la paleta del indicador flotante (`#161B22`, acento `#AEC4DA`), `ToggleSwitch`
> propio, botones primario/secundario/peligro, campos con etiqueta superior y barra inferior fija
> con estado y Save/Cancel. System color mode Dark para los controles nativos. El journal de
> transcripciones y el log de diagnóstico pasaron de General a **Diagnostics → Privacy**; el resto
> de ajustes conserva su sección lógica. Sin cambios de lógica: guardado, normalización, descarga,
> credenciales, tests de conexión y reglas por app siguen igual.
>
> Revisión de producto (2026-11-27): tema oscuro minimalista acorde con la barra de grabación;
> bordes y esquinas sin píxeles heredados; footer más alto y botones centrados para que Save/Cancel
> no se recorten; el indicador se ancla al **caret de texto** (GetGUIThreadInfo + UI Automation en
> segundo plano), no al puntero del ratón. Verificado a 100 % y con pasadas de escala 1,25×/1,5×
> (todos los monitores del equipo de pruebas informan 96 DPI).

### Objetivo

Que la pantalla de configuración deje de parecer un formulario de 2005: navegación lateral, tarjetas,
tipografía y espaciado consistentes, interruptores en lugar de casillas, botones claros y una
jerarquía visual fácil de recorrer. **Sin cambiar el comportamiento** de ningún ajuste.

### Alcance

- Ventana ~1000×740, `AutoScaleMode.Dpi`, fondo `#F5F7FA`, tarjetas blancas redondeadas (radio 12),
  borde `#E5E9F2`, sombra sutil opcional.
- Navegación lateral de 220 px con secciones: **General, Speech, AI correction, Diagnostics, About**.
  Elemento seleccionado con barra de acento y fondo suave; hover.
- Contenido con scroll, padding 24 px, títulos 13 pt semibold, descripciones 9 pt gris.
- Controles:
  - `ToggleSwitch` propio para los booleanos (start minimized, indicator, auto-insert, restore
    clipboard, copy on failure, diagnostic logs, save transcripts, voice commands, AI enabled).
  - Botones primarios (acento, texto blanco, radio 8), secundarios (blanco con borde) y destructivos.
  - Campos con etiqueta superior, altura 32, borde suave; combos con el mismo estilo.
  - Filas de formulario con separación 12/16; agrupaciones en tarjetas (“Startup”, “Shortcut”,
    “Insertion”, “Language”, “Model”, “Provider”, “Correction”, “Vocabulary”, “Application rules”,
    “Privacy”).
- Mantener **todos** los controles y eventos actuales: atajo, modo del atajo, doble pulsación,
  idioma, Language handling, descarga del modelo, proveedor, URL, modelo, clave, perfiles, reglas por
  app, vocabulario, timeout, max chars, test de conexión, test de corrección, journal, diagnóstico.
- Barra inferior fija con estado y **Save / Cancel**.
- Eliminar el `TabControl`; el contenido se construye con `TableLayoutPanel`/`FlowLayoutPanel` y
  helpers (`AddCard`, `AddRow`, `AddToggleRow`) para no repetir posiciones manuales.
- Tema claro moderno en `Theme`: `Background #F5F7FA`, `Panel #FFFFFF`, `TextPrimary #111827`,
  `TextSecondary #6B7280`, `Border #E5E9F2`, `Accent #2563EB`, `Success #16A34A`, `Danger #DC2626`.
- Accesibilidad: tab order lógico, foco visible, textos con contraste, no depender solo del color.

### Tests y aceptación

- Los 278 tests siguen verdes.
- Abrir Settings, recorrer las cinco secciones, cambiar y guardar cada ajuste; reabrir y comprobar
  que persiste.
- Probar: atajo y modo, idioma/mixed, descarga de modelo (sin descargar), reglas por app, vocabulario,
  AI test (solo conexión), journal toggle, comandos de voz, guardar/cancelar.
- La ventana se ve bien a 100 %, 125 % y 150 % de DPI y no corta controles.
- Sin cambios de lógica: los diffs deben ser de presentación y estructura, no de comportamiento.

### Prompt de la sesión

````text
Trabaja en C:\ruta\al\proyecto\VoiceFlow (no es git). Implementa el Sprint 7 del
roadmap docs/ROADMAP.md: rediseño moderno de la pantalla de Settings, sin cambiar comportamiento.

Contexto: SettingsForm.cs es un Form WinForms de 820×720 con un TabControl y páginas construidas a
mano (General, Speech, AI correction, Diagnostics). Usa Theme.cs (colores/fuentes), HotkeyEditor y
controles estándar. Hay 220+ tests y la app se empaqueta con build\Package.ps1. SDK local:
& "$env:USERPROFILE\.dotnet\dotnet.exe" build VoiceFlow.sln -c Release
& "$env:USERPROFILE\.dotnet\dotnet.exe" test VoiceFlow.sln -c Release

Objetivo: una Settings moderna y fácil de usar, manteniendo exactamente los mismos ajustes y
eventos.

Requisitos:
1. Sustituir el TabControl por navegación lateral (220 px) + panel de contenido con scroll: General,
   Speech, AI correction, Diagnostics, About. Selección con acento y hover.
2. Tarjetas blancas redondeadas (radio 12, borde #E5E9F2) sobre fondo #F5F7FA; padding 24; títulos
   13 pt semibold y descripciones 9 pt #6B7280; espaciado consistente.
3. ToggleSwitch propio para los booleanos; botones primario/secundario/peligro; campos con etiqueta
   superior y altura 32; combos y textboxes con estilo uniforme. Barra inferior fija con estado y
   Save/Cancel.
4. Reorganizar en tarjetas: Startup, Shortcut, Insertion, Language, Model, Provider, Correction,
   Vocabulary, Application rules, Privacy/Diagnostics. Mantener TODOS los controles y eventos
   actuales (atajo, modo, doble pulsación, idioma, language handling, descarga, proveedor, URL,
   modelo, clave, perfiles, reglas por app, vocabulario, timeout, max chars, tests, journal, comandos
   de voz).
5. Usar TableLayoutPanel/FlowLayoutPanel y helpers (AddCard, AddRow, AddToggleRow) en lugar de
   posiciones manuales; no romper el DPI (probar 100/125/150 %).
6. No cambiar la lógica de guardado, normalización, descarga, credenciales, test de conexión ni
   reglas. Solo presentación y estructura.
7. Accesibilidad: tab order lógico, foco visible, contraste, no depender solo del color.
8. Actualizar Theme con la paleta clara moderna; documentar en README/ARCHITECTURE una captura o
   descripción del nuevo layout.

Tests: los existentes deben seguir verdes; prueba manual de cada sección y de persistencia al
reabrir. Al terminar: tests verdes, MSIX regenerado, app reiniciada y resumen con secciones,
decisiones visuales y cualquier control que se haya movido.
````

---

## Checklist de cierre de cada sesión

- [ ] `dotnet build VoiceFlow.sln -c Release` sin warnings nuevos.
- [ ] `dotnet test VoiceFlow.sln -c Release` todo verde.
- [ ] `docs/ROADMAP.md` actualizado si cambió el alcance.
- [ ] README / ARCHITECTURE / TROUBLESHOOTING con la función nueva.
- [ ] MSIX regenerado y app reiniciada.
- [ ] Journal revisado con un dictado real (si el usuario lo permite).
- [ ] Sin regresiones: “O sea que” se conserva; el fallback crudo sigue; el audio no sale.

## Después (backlog, no ahora)

1. Historial/diff local con “aprender esta palabra” y deshacer/reemplazar última inserción.
2. Modo sensible: no enviar texto a la nube desde gestores de contraseñas/banca.
3. Corrección 100 % offline con Ollama/LM Studio en un clic.
4. Comandos y autoformato: “punto y aparte”, listas, numeración, mayúsculas.
5. Plantillas/snippets (“mi firma”, “mi email”).
6. Instalador firmado y actualizaciones automáticas.
7. Modo reunión/notas largas con párrafos y marcas de tiempo.
