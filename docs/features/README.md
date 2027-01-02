# Features de nüün

Una fila por feature: qué hace, en qué estado está, dónde vive su código y con qué se coordina. El estado con su evidencia está en [STATUS](../STATUS.md#por-área), y el orden de trabajo en el plan.

**Estados:**
- **En uso:** el usuario lo usa o lo aceptó con equipo real.
- **Instalado:** está en la app de la M1, pero falta que el usuario lo revise.
- **En código:** está en `main`, sin instalar.
- **Propuesta:** diseño, sin código.

## Media: ingresar, respaldar y preparar

| Feature | Qué hace | Estado | Código | Doc y contratos | Se coordina con |
| --- | --- | --- | --- | --- | --- |
| Ingreso (Entrada → Flujo → Resultado) | Lee una tarjeta o carpeta, asigna proyecto por unidad, arma un plan, copia, verifica con SHA-256 y libera la fuente según la política | En uso | `planner.rs`, `transfer.rs`, `layout.rs`, `handycam.rs`, `sony.rs`; app `IngestFlow.swift`, `ImportViews.swift`, `PlanTable.swift` | [ventana](nuun-window.md), [ingreso v1](../contracts/ingest-flow-v1.md), [nombres v1](../contracts/media-naming-v1.md) | Recetas (`engine/crates/nuun-recipe`) |
| Archivo y trabajo por unidad | Qué va sólo a MEDIA y qué también a EDICION; «+ Edición» por clip | Instalado, con 4 decisiones abiertas | `planner.rs`, `handycam.rs`; `ImportViews.swift` | [ingest-work-choice](ingest-work-choice.md), [política de copias](replication-policy.md) | Flujos y recetas |
| Recetas y Flujos | Familias de tarjeta, dispositivos por EXIF, categorías y flujos de misión como datos; editor de flujos con variantes propias que cambian el plan de Ingreso | Reconocer, en uso; editor (F1 a F3: variantes, conectar, filtro por tipo y probar), instalado en la M1; en Windows, visto en QA (27 dic) | `engine/crates/nuun-recipe`, `flow_plan.rs`, `flow_variants.rs`, `flow_try.rs`; `FlowsView.swift`, `FlowEditor.swift`, `NodeCanvas.swift`, `IngestFlowChoice.swift` | [editor de flujos](flow-editor.md), [ingreso v1](../contracts/ingest-flow-v1.md) | — |
| Dron y misiones | Registro de misiones, trabajo JPG, DNG a pedido y exports tardíos | En uso | `missions.rs`, `mission_review.rs`, `dng.rs`; `Missions.swift` | [atlas-drone v1](../contracts/atlas-drone-v1.md) | Atlas, nove (A77) |
| Capturas de devyat | Bandeja de sesiones terminadas, bundles completos, liberación con relink de Clipper | En uso | `captures.rs`, `clipper_release.rs` | [operaciones](../operations.md#bandeja-devyat-proyectos-y-liberar-espacio), [contratos](../contracts/README.md) | devyat, Clipper |
| devyat de otra Mac | Mover lo grabado en la M4 a MEDIA y EDICION de la M1 por la red local, verificado, y liberarlo en la M4 | En uso para traer (E2): ofrecer, ver, traer y recibo con origen. Las Macs se conectan por la cuenta y «Traer N de M4» está en devyat (22 dic, instalado en las dos; ya se conectaron y leen lo que ofrece la otra). Miniaturas y vista previa sin copiar (23 dic, instalado en las dos y visto en ventana). «Mover N» trae juntas las que ya tienen proyecto (23 dic, instalado en las dos y usado con 4 grabaciones reales de la M4). Liberar en la M4 (E3): en código el 27 dic, probado sólo con archivos de prueba; instalado en las dos Macs, sin usar con una sesión real | [`remote_capture.rs`](../../engine/crates/nuun-media/src/remote_capture.rs), [`remote_release.rs`](../../engine/crates/nuun-media/src/remote_release.rs), [`link.rs`](../../engine/crates/nuun-media/src/link.rs), [`RemoteCaptureSection.swift`](../../native/Nuun/Sources/Nuun/RemoteCaptureSection.swift) | [stalker de otra Mac](stalker-other-mac.md) | Agente (`nu9ve-link-v1`), devyat, Clipper |
| Cierre de proyecto | Finales, publicados, regenerables de Clipper y transcripciones a MEDIA | En uso | `closeout.rs`, `editorial.rs`, `transcripts.rs`; `ProjectClosureView.swift` | [cierre v1](../contracts/project-closeout-v1.md) | Clipper |

## Poner al día e Inicio

| Feature | Qué hace | Estado | Código | Doc y contratos | Se coordina con |
| --- | --- | --- | --- | --- | --- |
| Poner al día | Junta lo pendiente (tarjetas, devyat, finales, conversaciones, cierres) y lo corre en un solo recorrido | En uso, también desde el Launchpad | `save_all.rs`, `flow_plan.rs`; `FlowRun.swift`, `SaveAllView.swift` | [poner al día](save-all.md), [recorrido](flow-runner.md) | Agente (MIDI) |
| Inicio por pendientes | Paneles sólo para lo que tiene algo que hacer, ordenados por urgencia | Instalado | `HomeWorkspaceView.swift`, `HomeCatchup.swift` | [revisión de UX](ux-review-2026-12-17.md) | — |
| Luces en Inicio | Hue y Kasa por el agente; focos, colores, escenas y Launchpad. Pasarle a Navi los equipos del hogar es una propuesta de complemento: Navi ya busca solo en su subred | En uso | `HomeLightsView.swift`, `HomeLightPadStrip.swift`, `SuiteLightsView.swift` | [luces](home-lights.md), [luces v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-lights-v1.md) | Agente del core, Navi |
| Equipos en Inicio | Una fila por equipo de la cuenta, con las grabaciones que esperan ahí; menú para traerlas, cambiar el nombre, ver detalles y desconectar | Instalado (18 dic); filas cortas y menú, en las dos Macs (22 dic) | `SuiteDevices.swift`, `SuiteLinks.swift`, `HomeDevicesView.swift` | [revisión §7](ux-review-2026-12-17.md#7-revisión-de-la-build-bf7342de35c7-18-dic) | Agente (`cloud_v1`), Navi |
| Launchpad y página de la suite | Recorrer ingreso y «Poner al día» con MIDI; la página que abre las apps de la suite | En uso | `ControllersView.swift`, `ControllerCatchup.swift`, `SuitePageView.swift` | [mapa del Launchpad](save-all.md#resultado-en-el-launchpad--2026-12-01), [surface v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-surface-v1.md) | Agente del core |

## Biblioteca, discos y suite

| Feature | Qué hace | Estado | Código | Doc y contratos | Se coordina con |
| --- | --- | --- | --- | --- | --- |
| Biblioteca y Proyectos | Catálogo, recuperar y entregar desde archivo, proyectos en lista o tarjetas | En uso (tarjetas instaladas) | `projects.rs`, `delivery.rs`, `restore.rs`; `ProjectsView.swift` | [flujos de producto](product-flows.md) | — |
| Discos y espacio | Qué ocupa cada disco, qué tiene copia y qué se puede liberar; acumulados | En uso | `storage/`, `coverage.rs`, `accumulations.rs`; `StorageView.swift`, `DisksView.swift`, `AccumulationsView.swift` | [mapa de almacenamiento](storage-map.md) | — |
| Identidad de discos y adopción (F0) | Un disco se reconoce en cualquier Mac; adoptar su índice en sólo lectura | En uso en la M1 | `suite_volume/`, `suite_device.rs` | [volumen v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-volume-v1.md), [suite-volume F0](../contracts/suite-volume-f0.md) | Agente, otras Macs |
| Discos de trabajo y conversaciones | Copia verificada entre discos de trabajo y respaldo de conversaciones por dispositivo | En uso; un solo paso desde el 17 dic | `work_copy.rs`, `conversations.rs`; `SuiteFlowsView.swift` | [discos y conversaciones](suite-disks-flows.md), [copia de trabajo v1](../contracts/suite-work-copy-v1.md), [conversaciones v1](../contracts/suite-conversations-v1.md) | nove, Atlas |
| Perfiles de la suite | Perfiles creativos por Mac y el registro de perfiles | En uso (inventario) | `suite_profiles.rs`, `settings.rs` | [STATUS](../STATUS.md#por-área) | Core (`nu9ve-profiles`) |
| Música y carpetas vivas | Liberar, analizar y respaldar SONIDO y samples | En código (CLI y RPC) | `living.rs`, `ableton.rs` | [música](music-flows.md) | curado |

## Notas, cuenta y proyectos de código

| Feature | Qué hace | Estado | Código | Doc y contratos | Se coordina con |
| --- | --- | --- | --- | --- | --- |
| Bandeja y Notas rápidas | Las notas y enlaces de todas las apps (`nu9ve-items-v1`), con las de otros dispositivos, y su revisión una por una desde «Poner al día» | Instalado; la revisión, sólo en la M1 (26 dic). En Windows, el orden y el filtro por app están en código (2 ene, visto en QA) | `items.rs`, `links.rs`; `TrayView.swift`, `TrayReviewView.swift`, `LinksView.swift`, `InboxView.swift` | [items v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-items-v1.md), [Bandeja](product-flows.md#bandeja) | devyat, Navi, agente |
| Jornadas | Lo grabado en cada salida, junto en una línea de tiempo por fuente; asignar proyecto a lo que no está guardado y sumar la tarjeta conectada | Instalado, sólo en la M1 (26 dic); en Windows, visto en QA (27 dic). Falta corregir salidas (J3) | `days.rs`, `day_projects.rs`; `Days.swift`, `DaysView.swift`; `Days.cs`, `DaysPage.cs` | [jornadas](day-and-search.md#1-vista-por-jornada) | devyat (sesiones), notas de la suite |
| Lo dicho | Buscar una palabra o frase en los videos respaldados que Clipper transcribió y en las notas, y ver el video en ese minuto | Instalado en la M1 (27 dic); pide un Clipper con `transcripts-cached`. En Windows, visto en QA (27 dic), sólo con lo transcrito en MEDIA. «Respaldar transcripciones» (B2), instalado en la M1 (27 dic): copia a MEDIA lo que sólo está en la caché de Clipper; pide `--files`. Falta la primera copia real, transcribir más (B3) y su hoja en Windows, que por ahora lo dice al pie (2 ene) | `speech.rs`, `speech_backup.rs`; `Speech.swift`, `SpeechView.swift`, `SpeechBackupView.swift` | [buscar por lo dicho](day-and-search.md#2-buscar-por-lo-que-dijiste), [transcripciones de Clipper](../contracts/clipper-transcripts-v1.md#4-la-caché-27-dic-2026) | Clipper (su caché), notas de la suite |
| Cuenta y llave del espacio | Entrar a la cuenta, la llave cifrada, aprobar dispositivos y traer sus notas (K4, N2) | Instalado, con la sesión vigente y la llave en las dos Macs; falta aceptar la vista. Si se retira Navi Notas de la Mac (pregunta 139 de inner-core), aquí se crea la llave y se aprueba el teléfono | `AccountSettings.swift`, `AccountSpaceSettings.swift`, `NuunCore/NuunAccount.swift` (el modelo, `SuiteAccountStore`, es del core) | — | Agente, nube, Navi |
| Proyectos de código | Repos con su estado, traer, bajar, subir, grupos, panel en Inicio y commit | C1 a C4, en uso en la M1; C5 (commit y subir por separado, `.gitignore`), instalado ahí el 26 dic, falta un «Commit y subir» real. En Windows, los repos dormidos y «Más cambios» están en código (2 ene, visto en QA) | `code_projects.rs`; `CodeProjectsView.swift` | [proyectos de código](code-projects.md) | — |
| Proyectos en Navi | Ver desde el celular los repos de cada Mac y, después, pedir traer, bajar o subir | P1b instalado en las dos Macs: la foto `code_projects_snapshot` y «Publicar mis proyectos» en Ajustes › Cuenta, apagado por omisión. Entrega por `Nu9veAccount` (agente 0.14, core `dc90120`). Falta verla en el iPhone con las fotos reales (P1d, de Navi) | `code_projects.rs` (`snapshot`); `ProjectsPublishing.swift`, `AccountSettings.swift` | [§8 de proyectos de código](code-projects.md#8-hacia-navi-y-las-otras-máquinas), [contrato](../../vendor/nu9ve-core/contracts/nu9ve-projects-v1.md) | Agente (`cloud_v1` 0.13), nube, Navi (Equipos) |
| Servidor MCP | Un asistente lee el catálogo y lleva la app a un lugar | En código | `engine/nuun-engine` (`serve`) | [MCP](../mcp.md), [MCP v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-mcp-v1.md) | — |

## Plataformas

| Feature | Qué hace | Estado | Código | Doc y contratos |
| --- | --- | --- | --- | --- |
| Oferta del agente | Sin agente en la Mac, la hoja «Funciones de la suite» lo ofrece una vez; después, en Ajustes › Suite y Cuenta y en Inicio › Equipos | Instalado (21 dic); falta verla en una Mac sin agente | `NuunCore/SuiteAgent.swift`, `SettingsView.swift`, `HomeDevicesView.swift` | [agente §3.2 (core)](../../vendor/nu9ve-core/contracts/nu9ve-agent-v1.md#32-ofrecerlo-al-primer-uso-versión-menor-del-2026-12-14) |
| App de macOS | Ventana compacta, selección y completa, temas del core, avisos y sonidos | En uso | `native/Nuun` | [ventana](nuun-window.md), [macOS app (core)](../../vendor/nu9ve-core/contracts/macos-app-v1.md) |
| Instalador de la Mac | Desde su disco, la app enseña el tablero de andén y se copia sola a Aplicaciones; «Licencias de terceros» en Acerca de | Publicado con la 0.2.0 (29 dic). Selector ES/EN, acción según la versión y salida por estilo instalados en la M1, sin publicar. Apertura real probada con Cartel | `Installer/NuunInstaller.swift`, `Installer/BoardScene.swift`, `Installer/BoardExit.swift`; `scripts/release.sh` | [la descarga](../release.md#the-mac-download) |
| Versiones nuevas | Una vez al día como mucho, nüün lee las releases públicas de GitHub y avisa en la ventana: descargar, después u omitir. También desde el menú, en Acerca de y en Ajustes › Versiones, donde se apaga. No descarga ni instala nada | En la 0.3.0 de Mac y desde la 0.1.0.14 de Windows. Con pruebas en la Mac y en el core; el aviso con una versión posterior de verdad se verá al publicar la siguiente | `Nuun/AppUpdates.swift`, `Nuun/Platform/AppUpdates.cs` | [versiones nuevas v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-updates-v1.md) |
| Catálogo de pantallas | 29 pantallas con datos inventados, capturadas en segundo plano en los ocho aspectos; `status` dice cuándo repetirlas | En uso en la Mac (21 dic); falta Windows | `screens.json`, `QAScreens.swift`, `QADemo.swift` | [cómo se usa](../development.md#catálogo-de-pantallas), [pantallas v1 (core)](../../vendor/nu9ve-core/contracts/nu9ve-screens-v1.md) |
| Motor en Rust | El único motor: CLI, RPC y MCP | En uso | `engine/` | [README del motor](../../engine/README.md) |
| Cliente de Windows | [Instalador bilingüe con salida por estilo](../../native/windows/README.md#paquete-y-setup) en código. WinUI 3 con el mismo motor. Desde los lotes 1 y 2 del 18 dic tiene el shell, Inicio con «Poner al día», Ingreso de cinco pasos, Flujos, el editor de flujos, Biblioteca de ocho subpestañas (con Jornadas y Lo dicho), Ajustes en ventana y el área de notificación con avisos y `nuun://` | **Instalado y en uso en el PC** (0.1.0.3, 26 dic); sin probar con una SD ni un disco USB reales. Faltan eso, recorrer todas las pantallas, probar la suite con aparatos reales y la firma pública ([estado por fase](windows-parity.md#0-estado-por-fase-lotes-1-a-3)) | `native/windows` | [plan de paridad](windows-parity.md), [README](../../native/windows/README.md), [Windows (core)](../../vendor/nu9ve-core/docs/platforms/windows.md) |

## Propuestas y revisiones

- [Editor de flujos](flow-editor.md): grafo editable con panel derecho, por fases (F1 a F3 instaladas en la M1 y vistas en QA en Windows; F4, propuesta).
- [Corregir jornadas, y respaldar y ampliar lo que se puede buscar](day-and-search.md): también ofertas con nüün cerrada y pedidos desde Navi (propuesta del 26 dic).
- [Flujos de producto](product-flows.md): navegación, ciclo de vida del proyecto y recetas (propuesta del 30 oct; lo hecho está marcado).
- [Dashboard y launcher](dashboard-launcher.md): backlog de ideas. Conviene reconciliarlo con el PLAN antes de tomar una fila.
- [Revisión de UX del 17 dic](ux-review-2026-12-17.md): lo que el usuario pidió en su recorrido y lo que decidió.
- [devyat de otra Mac](stalker-other-mac.md): mover lo grabado en la M4 a la M1 por la red local, con origen en el recibo, y mientras tanto grabar en el SSD de trabajo (18 dic).
- [Windows a la par de la Mac](windows-parity.md): cómo es la app de Mac, qué tiene Windows y las fases W0 a W7 para cerrar la diferencia (18 dic).
- Las revisiones y auditorías ya cerradas están en la historia de la bitácora.

## Agregar o actualizar una feature

1. Si tiene diseño propio, va en `docs/features/<nombre>.md`, con una línea de estado arriba.
2. Agrega o actualiza su fila aquí y la de su área en [STATUS](../STATUS.md#por-área).
3. Si cambia un acuerdo con otra app, actualiza su contrato ([contratos](../contracts/README.md)).
4. Lo fechado (corridas físicas, inventarios de discos, revisiones cerradas) va a la bitácora, no aquí.
