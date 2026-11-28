# VoiceFlow en Android — plan revisado: burbuja flotante

Fecha: 2026-11-27. Segunda revisión tras descartar el teclado (IME). El objetivo sigue siendo
**audio local, inserción directa y privacidad**, pero la interfaz será una **burbuja flotante**.

## 1. Resumen ejecutivo

- **No se construye un teclado.** La burbuja flotante es mucho menos trabajo, no sustituye el teclado
  del usuario y encaja con el gesto “toco, hablo, aparece”.
- **Stack:** Kotlin + Jetpack Compose, `AudioRecord` 16 kHz, **sherpa-onnx** (Whisper int8 + VAD),
  `AccessibilityService` para insertar, `TYPE_ACCESSIBILITY_OVERLAY` para la burbuja, corrección IA
  solo texto con los mismos proveedores.
- **Inserción directa:** sin teclado, la única vía para escribir en cualquier app es un
  **servicio de accesibilidad**. La burbuja puede vivir dentro de ese servicio como overlay de
  accesibilidad, sin pedir `SYSTEM_ALERT_WINDOW`.
- **Solo APK:** sin revisión de Play, pero Android 13+ exige “Allow restricted settings” para activar
  accesibilidad en apps instaladas fuera de la tienda. Hay que guiar al usuario.
- **Estimación:** spike 2 semanas → MVP 6–8 semanas → edición de selección 2 semanas → pulido 3–4
  semanas. **Total 3–4 meses** con un Android senior.
- **Riesgo principal:** la fiabilidad de la accesibilidad en apps reales (WhatsApp, Chrome, Notas,
  campos seguros) y las restricciones de micrófono en segundo plano de Android 14/15. El spike debe
  medirlo antes de invertir.

### Decisiones tomadas (2026-11-27)

1. Proyecto independiente, **solo APK** (sin Play Store).
2. **Nada de teclado**: burbuja flotante + inserción directa.
3. **Accesibilidad** como mecanismo de inserción; portapapeles solo como fallback.
4. Corrección IA **en la nube y solo texto**, mismos proveedores que Windows.
5. Audio **siempre local**.

## 2. Qué se reutiliza y qué no

| Activo de Windows | ¿Reutilizable? | Nota |
| --- | --- | --- |
| Prompts y perfiles | **Sí, como texto** | Mismos prompts; portar a Kotlin/JSON. |
| Perfiles por aplicación | **Concepto sí** | En Android se mapea por `packageName` (`com.whatsapp`). |
| Vocabulario personal | **Sí** | Import/export JSON. |
| Journal | **Sí, rediseñado** | Room/SQLite; cifrado opcional; exportación. |
| Chunking 20/30 s | **Sí, algoritmo** | Portar; en Android además VAD. |
| Fallback a crudo | **Sí** | Misma filosofía. |
| Adaptadores de proveedores | **Sí, reescritos** | OkHttp; mismos payloads. |
| Indicador compacto | **Sí, rediseñado** | Burbuja Compose/Canvas. |
| WinForms/Win32/hooks/UIA/MSIX | **No** | Se sustituyen por Android. |
| Whisper.net/Vulkan | **No** | sherpa-onnx/whisper.cpp con NEON. |

## 3. La burbuja y la inserción directa

### Burbuja

- Ventana **`TYPE_ACCESSIBILITY_OVERLAY`** creada por el `AccessibilityService` (no requiere
  `SYSTEM_ALERT_WINDOW`; el usuario ya activa accesibilidad para insertar).
- Circular, ~56 dp, translúcida, arrastrable, con onda mientras graba y pulso mientras la IA trabaja.
- Toque = empezar/parar. Toque largo = menú (editar selección, idioma, ajustes, ocultar).
- Se oculta sola tras un tiempo o con una X; se puede anclar.
- Sin foco de teclado (`FLAG_NOT_FOCUSABLE`) salvo en el menú.

### Inserción (sin teclado)

1. **Camino principal: `ACTION_SET_TEXT`.**
   - `AccessibilityNodeInfo` con foco de entrada (`FOCUS_INPUT`), editable.
   - Leer texto y selección (`selectionStart`/`selectionEnd` si están disponibles).
   - Construir el texto nuevo (texto previo + transcripción + texto posterior) y aplicar
     `ACTION_SET_TEXT`; después `ACTION_SET_SELECTION` en el punto de inserción.
   - Para editar selección: sustituir solo el rango seleccionado.
2. **Fallback: portapapeles + `ACTION_PASTE`.**
   - Para editores que rechazan `ACTION_SET_TEXT`; si tampoco aceptan pegar, se copia y se avisa
     “Pega manualmente”.
3. **Nunca** se inyectan teclas ni se lee la pantalla completa: solo el nodo enfocado y su texto.
4. **Campos seguros** (contraseñas, banca) suelen bloquear accesibilidad: se copia al portapapeles y
   se avisa; no se fuerza.
5. **Selección para reescribir:** leer el texto seleccionado del nodo; si no se puede, `ACTION_COPY`
   y leer el portapapeles; si no, pedir al usuario que lo copie.

### Permisos y restricciones Android

- **Accesibilidad:** el usuario la activa en Ajustes → Accesibilidad → VoiceFlow. En Android 13+,
  para APK sideload, antes hay que pulsar **“Allow restricted settings”** en la ficha de la app.
  Hay que guiarlo con capturas y explicar exactamente qué puede leer el servicio.
- **Micrófono:** permiso en tiempo de ejecución.
- **Notificaciones:** Android 13+; la burbuja puede mostrar una notificación persistente.
- **Servicio en primer plano:** Android 14+ exige tipo `microphone` y arrancarlo desde una pantalla
  visible. Hay que probar si se puede iniciar desde la burbuja/servicio de accesibilidad; si no,
  mantener un FGS “listo” iniciado desde la app y abrir el micrófono solo al tocar.
- **Batería:** los fabricantes (Xiaomi, Samsung, Huawei) matan servicios; guía de optimización.
- **Sin Play:** no hay revisión, pero la confianza del usuario es el activo; código abierto y sin
  telemetría ayudan.

## 4. Motor de voz on-device

| Motor | Calidad ES/EN | Streaming | Tamaño | Integración | Riesgo |
| --- | --- | --- | --- | --- | --- |
| **sherpa-onnx** (Whisper int8 + VAD) | Alta | Chunks + VAD | 40–200 MB | AAR/JNI oficial | Modelo grande en gama baja |
| **whisper.cpp JNI** | Alta | Chunks | 40–200 MB | Ejemplo Android | Mantenimiento del binding |
| **Vosk** español | Media | Sí | 40–60 MB | Muy buena | Precisión inferior |
| **SpeechRecognizer de Android** | Variable | Sí | 0 | Trivial | Puede usar la nube de Google |

**Recomendación:** sherpa-onnx con Whisper `base`/`small` int8 y VAD Silero. Medir en un dispositivo
real; ofrecer `tiny/base` en gama baja. Evitar el reconocedor de Google por privacidad.

- Objetivo: 5 s de audio → **< 1,5 s** gama alta, **< 2,5 s** gama media.
- RAM < 300 MB con small int8; modelo en disco con descarga guiada y checksum.
- ABIs `arm64-v8a` + `x86_64` emulador; librerías nativas alineadas a **16 KB** (Android 15+).

## 5. Arquitectura

```text
┌──────────────────────── App (Kotlin + Compose) ──────────────────────────┐
│ Onboarding · Settings · History/Journal · Model manager · Privacy        │
└───────────────▲──────────────────────────────▲───────────────────────────┘
                │                              │
     ┌──────────┴──────────┐        ┌──────────┴──────────┐
     │ AccessibilityService│        │ Foreground service   │
     │ burbuja overlay     │        │ AudioRecord + VAD    │
     │ ACTION_SET_TEXT     │        │ (micrófono)          │
     └──────────┬──────────┘        └──────────┬──────────┘
                │                              │
     ┌──────────▼──────────┐        ┌──────────▼──────────┐
     │ Inserción / selección│       │ ASR sherpa-onnx      │
     └──────────┬──────────┘        └──────────┬──────────┘
                │                              │
     ┌──────────▼──────────────────────────────▼──────────┐
     │ Core Kotlin: settings, perfiles, vocabulario,       │
     │ journal, chunker, fallback, import/export           │
     └──────────────────────────┬──────────────────────────┘
                                │
     ┌──────────────────────────▼──────────────────────────┐
     │ Corrección IA opcional (texto, nube)                │
     └──────────────────────────────────────────────────────┘
```

Módulos:

- `:app` (Compose, onboarding, ajustes, historial).
- `:core` (settings, perfiles, vocabulario, journal, chunker, normalizador).
- `:asr` (sherpa-onnx, VAD, modelos).
- `:ai` (OpenAI-compatible/OpenCode Go, timeout, fallback, listas).
- `:accessibility` (servicio, burbuja, inserción, selección).
- `:capture` (FGS de micrófono, audio).
- `:data` (DataStore, Room, Keystore).

## 6. Corrección IA

- Mismos proveedores que Windows; solo texto.
- El journal guarda crudo, petición y respuesta (opt-in).
- Fase 2: LLM local (MediaPipe/llama.cpp) para 100 % offline.
- Sin cuenta propia; claves en Keystore; export/import de vocabulario.

## 7. Privacidad y confianza

- El servicio de accesibilidad **solo** lee el nodo enfocado y su selección; no captura la pantalla,
  no registra pulsaciones, no envía datos.
- Sin red en el servicio de accesibilidad; la corrección IA va en un módulo separado y solo con texto.
- Aviso visible al activar accesibilidad: qué puede y qué no puede hacer.
- Journal opt-in, cifrado o excluido de backup; borrar todo desde ajustes.
- Sin telemetría por defecto; crash reporting opt-in.

## 8. Fases y estimación

| Fase | Duración | Entregable | Criterio de salida |
| --- | --- | --- | --- |
| **0. Spike** | 2 semanas | ASR sherpa-onnx + burbuja de accesibilidad + inserción en 2–3 apps + medidas. | ≤ 2,5 s para 7 s en gama media; inserción fiable en WhatsApp/Chrome/Notas; decisión de modelo. |
| **1. MVP** | 6–8 semanas | Burbuja completa, FGS de micrófono, VAD/chunks, descarga de modelo, ajustes (idioma, Mixed, perfiles, vocabulario), historial/journal, IA opcional, onboarding de permisos. | Dictar y insertar sin teclado; journal crudo/corregido; modo avión sin IA. |
| **2. Edición de selección** | 2 semanas | Selección + instrucción (“más corto”, “más formal”, “en inglés”) y reemplazo; también `ACTION_PROCESS_TEXT`. | Reemplazo correcto en Chrome/Gmail/Notas. |
| **3. Pulido** | 3–4 semanas | Modelos por dispositivo, batería/térmica, OEMs, actualizador APK, privacidad. | APK firmado, batería < 2 % por 10 min, sin ANR. |

**Total:** 3–4 meses. Sin teclado, el esfuerzo baja frente al plan IME.

## 9. Riesgos y mitigaciones

| Riesgo | Impacto | Mitigación |
| --- | --- | --- |
| Accesibilidad bloqueada en apps/campos | Alto | `ACTION_SET_TEXT` + fallback portapapeles + aviso; probar apps reales. |
| “Restricted settings” en Android 13+ | Alto | Onboarding con capturas; explicar el permiso; APK firmado y conocido. |
| Micrófono FGS en Android 14/15 | Alto | Probar arranque desde burbuja; si falla, FGS “listo” iniciado desde la app. |
| Fabricantes que matan servicios | Medio | Guía de batería por OEM; comprobar al arrancar. |
| ASR lento en gama media | Alto | Modelos tiny/base, VAD, chunks, selector rápido/preciso. |
| Confianza (accesibilidad = permisos potentes) | Alto | Código abierto, sin red en el servicio, sin logs, aviso claro. |
| Modelo 181 MB+ | Medio | Descarga guiada, Wi-Fi, checksum, modelos pequeños. |
| 16 KB page size | Medio | Librerías nativas actualizadas. |

## 10. Decisiones abiertas

1. **¿Aceptas accesibilidad?** Es la única vía de inserción directa sin teclado. Si no, la burbuja
   solo puede copiar al portapapeles (inserción manual).
2. **Comportamiento en campos seguros:** copiar + aviso (recomendado) o no hacer nada.
3. **Modelo por dispositivo:** automático por RAM/SoC o selector manual.
4. **Sincronización con Windows:** export/import JSON primero.
5. **Idiomas:** `es-ES` + `en-US` + Mixed desde el día uno.

## 11. Spike (2 semanas)

1. Proyecto nuevo `C:\ruta\al\proyecto\VoiceFlowAndroid`.
2. Instalar JDK 21 + Android SDK sin admin; `ANDROID_HOME`; Gradle wrapper.
3. App Kotlin/Compose con `AudioRecord` 16 kHz y un botón grabar/parar.
4. sherpa-onnx Whisper `base` int8 + VAD; medir 5/10/20 s, RSS, modelo, SoC.
5. `AccessibilityService` con burbuja `TYPE_ACCESSIBILITY_OVERLAY`; al tocar, graba y transcribe; al
   parar, inserta con `ACTION_SET_TEXT` en el nodo enfocado.
6. Probar en WhatsApp, Chrome y Notas; probar un campo de contraseña (debe fallar de forma segura).
7. Probar en Android 13, 14 y 15 si hay dispositivos; documentar “restricted settings” y FGS/micrófono.
8. APK debug + release firmado; informe con latencias, fiabilidad de inserción y decisión de modelo.

## 12. Entorno de desarrollo

Requisitos para compilar sin administrador, en una carpeta local del usuario:

- **Temurin JDK 21** (zip) y PATH.
- **Android command-line tools** + `platform-tools`, `platforms;android-35`, `build-tools;35.0.0`;
  aceptar licencias.
- **Gradle wrapper** en el proyecto.
- Dispositivo real con depuración USB (el emulador no mide latencia/batería).
- **NDK/CMake** solo si se compila whisper.cpp; el AAR de sherpa-onnx evita NDK.
- Keystore local para el APK release, fuera del repo.

## 13. Distribución APK

- GitHub Releases/web con APK firmado, checksum y changelog.
- Actualizador in-app con manifiesto firmado; `REQUEST_INSTALL_PACKAGES`; verificar firma.
- Compatible con Obtainium/F-Droid si se publica el repo.
- Aviso de privacidad visible en la app y en la descarga.
