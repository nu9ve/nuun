# devyat de otra Mac

Estado: **E2 en uso** (23 dic 2026: la persona trajo 4 grabaciones reales de la M4; las Macs se conectan por la cuenta, [§9](#9-conectar-las-macs-y-verlas-en-inicio-22-dic)): la M4 ofrece, la M1 ve «Capturas en la M4», planea, trae por el canal con relectura y SHA-256, y deja el recibo con el origen. **E3 en código** (27 dic, probado sólo con archivos de prueba; instalado en las dos Macs, sin usar): la M4 libera su original con ese recibo ([§12](#12-liberar-en-la-m4-e3-27-dic)). Lo que toca a la suite (el canal entre agentes y la regla de mover) está en [Mover entre máquinas](https://github.com/nu9ve/inner-core/blob/main/docs/mover-entre-maquinas-next.md). Aquí va lo de nüün. El orden está en el [PLAN](https://github.com/nu9ve/bitacora/blob/main/apps/nuun/PLAN.md#siguiente-en-orden-2026-12-17). Lo que quedó en el código está en [§8](#8-lo-que-quedó-en-e2-18-dic).

## 1. Lo que pidió y decidió el usuario

- **Las máquinas.** La M1 es donde edita: ahí viven MEDIA (el único) y el EDICION, siempre conectados. La M4 no tiene MEDIA. Tiene un SSD de trabajo, y devyat graba en su disco interno, que se está llenando.
- **El flujo.** Grabar en la M4 y que lo terminado pase por la red local a la M1, «casi como AirDrop», pero acomodado con la estructura de nüün. Así se engancha con Clipper, con neuf y con lo que grabó una cámara al mismo tiempo.
- **Mover por omisión.** La sesión desaparece de la M4 sólo cuando la M1 la verificó en todos sus destinos. Copiar (dejar el original en la M4) es la opción secundaria.
- **Red local primero.** Las dos Macs están en el mismo Wi-Fi. Fuera de la red local va después, sin rehacer esto.

## 2. Lo que ya hay

| Pieza | Sirve | Falta |
| --- | --- | --- |
| Bandeja de devyat ([`captures.rs`](../../engine/crates/nuun-media/src/captures.rs), [operaciones](../operations.md#bandeja-devyat-proyectos-y-liberar-espacio)) | Sesiones `completed`, bundle completo, sugerencia de proyecto, liberación con diario y reenlace de Clipper. Acepta una carpeta elegida en Ajustes → Capturas | Busca sólo en esta Mac. Saber si una sesión ya se archivó también es local (el catálogo de esta Mac) |
| Nombres ([naming v1](../contracts/media-naming-v1.md), `layout::stalker_facts`) | El nombre y la carpeta salen del manifiesto, no de la máquina: queda igual que si se hubiera grabado en la M1 | La hora visible se calcula en la zona de la Mac que planea; con las dos en la misma zona, da igual |
| Copia verificada ([transfer](../../engine/crates/nuun-media/src/transfer.rs), [copia de trabajo v1](../contracts/suite-work-copy-v1.md)) | `.ncpartial`, relectura y SHA-256, reanudación, recibos con `copied_by.device_id` | La fuente siempre es un archivo local |
| Agente e intercambio ([intercambio](../../vendor/nu9ve-core/contracts/nu9ve-exchange-v1.md)) | Identidad de dispositivo, emparejado, registros firmados | No hay canal de red entre agentes: es el paso E1 del core |
| [`nu9ve-recording-v1`](../../vendor/nu9ve-core/contracts/nu9ve-recording-v1.md) | Dice si se graba | Es local. No hace falta: sólo se ofrecen sesiones `completed` |

## 3. Mientras llega: liberar ya el disco interno de la M4

Sin código nuevo, para que la M4 deje de llenarse:

1. **devyat de la M4 graba en su SSD de trabajo.** devyat deja cambiar su carpeta y la registra en su `library.json`.
2. **El SSD viaja a la M1.** En nüün de la M1: Ajustes → Capturas → la carpeta de devyat de ese SSD. La M1 ingresa como siempre a MEDIA y EDICION y, tras verificar, libera los originales del SSD con su diario. Esto ya funciona: es la liberación local sobre un disco conectado a la M1.
3. **Lo que ya está en el disco interno de la M4:** copiarlo con el Finder al SSD (la carpeta de devyat completa, sin tocar los bundles) y seguir el paso 2. Se borra de la M4 a mano después de ver en la M1 el resultado verificado de cada sesión.

La otra opción es compartir la carpeta de la M4 por SMB y elegirla en la M1 con «Conservar el original» encendido. Sirve, pero nunca se ha probado sobre SMB, y el borrado en la M4 sigue siendo a mano.

## 4. El diseño

```text
M4                                                    M1
devyat termina ─► nüün publica la oferta (agente) ◄── canal local ──► «Capturas en la M4» en Inicio
                                                                        proyecto · Mover / Copiar · plan
agente M4 sirve los archivos de la oferta ──────────► motor de nüün M1 escribe .ncpartial en MEDIA y EDICION,
                                                                        relee y compara SHA-256
nüün M4 lee el recibo de la M1 ◄───────────────────── recibo firmado con el origen
libera el original con su diario (Mover)
```

### 4.1 Ofrecer (M4)

- Al terminar una sesión, y al abrir nüün, nüün de la M4 publica una **oferta** por sesión `completed` sin archivar: la raíz del bundle, cada archivo con su ruta, bytes y fecha, y el `manifest_sha256` ([`link_offer`](https://github.com/nu9ve/inner-core/blob/main/docs/mover-entre-maquinas-next.md#3-el-canal-local--nu9ve-link-v1-core-contrato-nuevo)).
- Si la app no está abierta, el agente lanza `nuun-engine serve` desde el registro de instalaciones, como ya hacen Clipper, Kyū y devyat.
- La oferta lleva el título y la sugerencia de proyecto del manifiesto. El canal sólo habla con pares emparejados, y son máquinas de la misma persona (decisión de lo personal en [varias máquinas §6.5](https://github.com/nu9ve/inner-core/blob/main/docs/suite-devices.md#lo-personal-y-el-análisis-de-todas-tus-máquinas): verlo en todas sus máquinas es la decisión que la persona toma al emparejar).

### 4.2 Ver y decidir (M1)

- Inicio y «Poner al día» muestran **«Capturas en la M4»**: cuántas sesiones, cuánto pesan, desde cuándo, y si la M4 está en línea.
- Asignar el proyecto funciona igual que con una sesión local (`project_picks`, fijados primero), incluida la sugerencia del manifiesto.
- **Mover** es la acción principal; **Copiar** está en el menú. Las dos usan los destinos del perfil: MEDIA y EDICION.
- Si la M4 no está en línea, el paso lo dice y no planea.

### 4.3 Traer (M1)

- **Fuente nueva en el planificador:** `remote_capture`, con `device_id`, `offer_id` y la sesión. El plan congela la oferta (rutas, bytes, fechas y `manifest_sha256`) en su digest, como hace con una sesión local.
- **La copia:**
  1. El motor pide cada archivo al agente local, que lo trae por el canal.
  2. El motor escribe `.nombre.ncpartial` en cada destino, relee del disco y compara con el SHA-256 que mandó la M4 al servir.
  3. Renombra sin reemplazar.
- Un corte de red deja el job `interrupted`, y se reanuda por rango.
- **Antes de copiar,** se vuelve a leer la oferta. Si el manifiesto cambió (devyat renombró la sesión), se replanifica.
- **Clipper de la M1** se reenlaza a la copia verificada, como hoy. Con el nombre de siempre y `captured_at_utc`, el bundle entra a Clipper y a neuf junto a lo que grabó una cámara a la misma hora. Para que se alineen, la M4 tiene que tener la hora sincronizada.

### 4.4 Recibo y origen

- El recibo del job lleva `origin: {device_id, device_name, offer_id, session_id, manifest_sha256}` y, por archivo, la ruta, los bytes y el SHA-256 verificado en cada destino requerido.
- Va al catálogo de la M1, a `.nu9ve/apps/nuun/` de cada disco destino y, firmado, a la carpeta de intercambio de la M1, que la M4 lee por el canal.
- La Biblioteca dice «Grabada en la M4». El bundle no cambia: devyat es dueño de su manifiesto.

### 4.5 Mover: liberar en la M4

Con la regla nueva de la suite ([mover §5](https://github.com/nu9ve/inner-core/blob/main/docs/mover-entre-maquinas-next.md#5-mover-la-regla-nueva)), nüün de la M4:

1. Lee el recibo firmado de la M1 (par emparejado y no revocado).
2. Comprueba que cubra **todos** los destinos requeridos y que los SHA-256 sean los que sirvió.
3. Vuelve a hashear el original para confirmar que no cambió.
4. Revisa las dependencias del Clipper de la M4 sobre esa sesión. Si Clipper de la M4 la usa, se conserva y se dice por qué.
5. Libera con el diario de siempre y marca la sesión como archivada en la M4.

Mover no pide otra confirmación en la M4: la confirmación fue «Mover» en la M1. La M4 avisa con una notificación de lo que liberó y de cuánto espacio recuperó. Con Copiar, la M4 sólo la marca «respaldada en la M1» y deja de verla como pendiente.

## 5. Qué toca a cada repo

| Repo | Trabajo |
| --- | --- |
| **core** | `nu9ve-link-v1` y el canal en el agente: Bonjour, TLS entre emparejados, `offers`, `fetch` por rangos, `exchange` y la entrega al motor local (E1) |
| **inner-core** | La regla de liberar con el recibo de un par, ya decidida. Falta la [pregunta 143](https://github.com/nu9ve/inner-core/blob/main/docs/preguntas.md) (si la aprobación en la cuenta basta para ser par) |
| **cloud, auth** | Nada para la red local. Después: la huella del canal en el registro de dispositivos y el relé cifrado |
| **nüün** | Ofertas de capturas, «Capturas en otra Mac» en Inicio, la fuente `remote_capture`, el recibo con origen y Mover (E2 y E3) |
| **devyat** | Nada. Sólo grabar en el SSD mientras tanto (§3) |
| **Clipper, neuf** | Nada nuevo: el reenlace y la sincronización por hora ya existen |

## 6. Fases

| Fase | Queda | Depende de |
| --- | --- | --- |
| **E0 · Las dos Macs al día** (usuario) | nüün y el agente actuales en la M4, la cuenta en las dos, la M4 aprobada con seis palabras, los agentes emparejados y F0 en la M4 ([pasos](../STATUS.md#pendientes-físicos-de-f0)) | Nada |
| **E2a · Ofrecer y ver** | **Hecho (18 dic)**, con un canal falso y con dos agentes en `127.0.0.1` ([§8](#8-lo-que-quedó-en-e2-18-dic)) | E1 (core `85f5d09`) |
| **E2b · Traer** | **Hecho (18 dic)**: plan, copia, reanudación y recibo con origen. Copiar funciona de punta a punta; Mover copia igual y deja el original | E1 en el agente |
| **E3 · Mover** | **En código (27 dic)**, con archivos de prueba y dos agentes en `127.0.0.1` ([§12](#12-liberar-en-la-m4-e3-27-dic)). Instalado en la M1 y la M4. Falta usarlo con una sesión real, con el sí del usuario | E2b |
| **E4 · Aceptación física** (usuario) | Una sesión real de la M4 a la M1 por Wi-Fi y otra por cable Thunderbolt, con tiempos en STATUS | E0 a E3 |

Fuera de la red local (Tailscale o el relé de la nube) se suma después, sin cambiar nada de nüün: sólo cambia por dónde llegan los bytes.

## 7. Riesgos y pruebas

- **Velocidad:** el Wi-Fi puede ser lento para varios GB. El plan muestra bytes y una estimación, y el progreso es el de siempre. Un cable Thunderbolt entre las Macs es la misma red local y mucho más rápido.
- **La M4 dormida o fuera:** el paso dice que no está en línea, y el job se reanuda cuando vuelve.
- **Sesión que cambia:** sólo se ofrecen `completed`. Si cambian el manifiesto o un archivo, la oferta se rechaza y se replanifica.
- **Borrar de más:** la M4 sólo libera lo que el recibo cubre en todos los destinos requeridos, con el SHA-256 de lo que sirvió y tras volver a hashear. Un recibo parcial no libera nada.
- **Pruebas automáticas:** dos `--state-dir` temporales con dos `device.json`, un canal falso que sirve un bundle de fixture, un corte a media copia, un recibo parcial que no libera y un original cambiado que no se libera. Nunca con las Macs, los discos ni las sesiones reales. La aceptación física es una corrida que pide el usuario.

## 8. Lo que quedó en E2 (18 dic)

Core fijado en `477964a` (`nu9ve-link` y el agente 0.13.0 con `link_v1`).

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Agente | [`link.rs`](../../engine/crates/nuun-media/src/link.rs) | Habla con el agente `suite` por `nu9ve-ipc` y trae archivos con `nu9ve_link::fetch`. Sin agente responde `no_agent`; sin `link_v1`, `agent_outdated`. En QA (`--state-dir`) sólo busca el agente en `NU9VE_ENGINES_DIR` |
| Ofrecer (M4) | [`remote_capture.rs`](../../engine/crates/nuun-media/src/remote_capture.rs), `capture_offers_publish` | Una oferta por sesión terminada sin archivar: raíz en la biblioteca y rutas `<bundle>/<archivo>`. Dura **3 días** y se renueva al pasar la mitad. Se retira la de una sesión que ya no está pendiente. La app la llama al leer la bandeja de devyat |
| Ver (M1) | `remote_captures` | Por Mac emparejada: si está en línea, y por oferta de nüün el manifiesto traído por el canal (≤ 1 MiB, con su SHA-256), título y proyecto sugeridos (`_untrusted`), bytes, fecha y si ya está en el catálogo |
| Planear (M1) | `remote_capture_plan(_document)` → [`planner.rs`](../../engine/crates/nuun-media/src/planner.rs) | El mismo planificador y el mismo `layout` que una sesión local, con la fuente `nu9ve-link://<device>/<offer>`. El plan lleva `origin` (`kind: remote_capture`, dispositivo, oferta, sesión, bundle, `manifest_sha256`, `mode`) dentro de su digest. Sin limpieza ni liberación de la fuente |
| Traer (M1) | [`transfer.rs`](../../engine/crates/nuun-media/src/transfer.rs) | Antes de copiar relee la oferta y el manifiesto. Escribe `.ncpartial` en todos los destinos a la vez, compara con el SHA-256 que sirvió la M4, relee del disco y renombra sin reemplazar. Un corte reintenta tres veces y deja el parcial; `resume` sigue desde el byte donde quedó. Un archivo cambiado en la M4 no llega |
| Recibo | `.ncreator/receipts/<job>.json` en cada destino, catálogo e intercambio | El recibo de siempre lleva `origin`. Además, `nuun-link-receipt/1` (origen, job, digest, volúmenes requeridos y por archivo el SHA-256 verificado en cada uno) va **firmado** a `apps/nuun/link-receipt-<job>.json` del intercambio y al catálogo (`link-receipt:<job>`) |
| Inicio (M1) | [`RemoteCaptureSection.swift`](../../native/Nuun/Sources/Nuun/RemoteCaptureSection.swift), [`RemoteCaptures.swift`](../../native/Nuun/Sources/NuunCore/RemoteCaptures.swift) | Dentro del panel devyat: «Capturas en <Mac>» con sesiones, peso y desde cuándo, al abrirla con «Traer N de <Mac>» ([§9](#9-conectar-las-macs-y-verlas-en-inicio-22-dic)). Cada sesión con su proyecto (sugerido del manifiesto) y **Mover**, con «Copiar y dejar el original» en el menú. Abre el plan para revisar, como cualquier ingreso |

**Distinto de §4.4:** el recibo en disco sigue en `.ncreator/receipts/` (con `origin`), no en `.nu9ve/apps/nuun/`. Moverlo es una decisión aparte.

**Pruebas:** `cargo test -p nuun-media remote_capture` (canal falso: ofertas, ver, planear, copiar con el mismo árbol que una sesión local, corte reanudado en la corrida y después con la M4 fuera, original cambiado, origen inválido) y `python3 -m unittest tests.test_stalker_other_mac` (dos agentes reales en `127.0.0.1`, emparejados, raíces en `tempdir`: de la oferta al recibo firmado que la M4 lee; la M4 fuera no planea). Nada con las Macs, los discos ni las sesiones reales.

**Lo que faltaba para E3** está en [§12](#12-liberar-en-la-m4-e3-27-dic). Sigue abierto quién publica las ofertas con la app cerrada (el agente lanzando `serve`) y Windows (el `fetch` por tubería con nombre no está portado: responde `not_ported`).

## 9. Conectar las Macs y verlas en Inicio (22 dic)

Aprobar una Mac en la cuenta basta: el agente 0.17.0 conecta entre sí las Macs de la cuenta que tienen la llave ([canal §2.1](../../vendor/nu9ve-core/contracts/nu9ve-link-v1.md)). Nadie las empareja a mano.

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Conexión | [`SuiteLinks.swift`](../../native/Nuun/Sources/NuunCore/SuiteLinks.swift) | Lee y cambia `link_account` del agente. Con un agente anterior no se muestra nada de la conexión |
| Aviso | `Model.followSuiteLinks` | Escucha `app.nu9ve.link.changed` y entonces relee las otras Macs. Nada pregunta cada cierto tiempo. Si hay una operación en curso, espera a que termine |
| Equipos | [`HomeDevicesView.swift`](../../native/Nuun/Sources/Nuun/HomeDevicesView.swift) | Una fila por equipo con «N grabaciones» o cuándo se vio. Su menú: traer grabaciones, cambiar nombre, detalles y desconectar o conectar. Bajo las filas sólo queda lo que pide algo a la persona; la versión del agente, la llave y las notas están en Detalles |
| devyat | [`InboxView.swift`](../../native/Nuun/Sources/Nuun/InboxView.swift) | «Traer N de M4» junto a «Preparar lote», sólo si esa Mac está en la red y tiene algo. Abre ahí mismo la lista de §8; cada sesión se trae con su propio plan |
| Nombre | Equipos y Ajustes | Un solo nombre por equipo en la cuenta y en su Mac; el agente los iguala |

**Falta:** elegir en Ingreso grabaciones de las dos Macs en un mismo lote.

## 10. Ver qué es cada grabación antes de traerla (23 dic)

El usuario no podía saber a qué proyecto mandar una grabación de la M4: todas se llaman parecido. Decidió tres imágenes por grabación y una vista previa, en filas parecidas a las de devyat y sin tres miniaturas fijas. Las de la otra Mac siguen aparte de las de aquí, sin intercalarlas por fecha.

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Preparar (M4) | [`CapturePreviews.swift`](../../native/Nuun/Sources/NuunCore/CapturePreviews.swift) | Al ofrecer sus sesiones, saca un cuadro al 10, 50 y 90 % del video y los junta en **un** JPEG por sesión, en `capture-previews/` del estado de nüün. Uno solo porque cada archivo cuesta una conexión de cerca de 1 s. Rehace el de un video que cambió y borra los de sesiones que ya no están pendientes |
| Ofrecerlas | app `nuun-preview` del [canal §4](../../vendor/nu9ve-core/contracts/nu9ve-link-v1.md#4-ofertas) | Oferta aparte de las sesiones: un nüün anterior no la ve y sigue igual. Dura 3 días y se renueva como las demás |
| Verlas (M1) | [`RemotePreview.swift`](../../native/Nuun/Sources/Nuun/RemotePreview.swift) | Cada grabación en una fila como las de aquí: **una** miniatura a la izquierda (la mitad) y, al pasar el cursor, el inicio y el final. Sólo un rótulo pequeño separa las de cada Mac. Si la otra no prepara las imágenes todavía, sale un icono y el ojo sigue sirviendo |
| Vista previa (M1) | [`LinkVideo.swift`](../../native/Nuun/Sources/NuunCore/LinkVideo.swift), [`LinkFile.swift`](../../native/Nuun/Sources/NuunCore/LinkFile.swift) | Espacio, doble clic o el ojo. Reproduce por rangos desde el socket local del agente, **sin temporal**: pide a la vez el inicio y el final (ahí suele estar el índice) y lo demás donde el reproductor va. `remote_captures` da `preview_path` y `preview_bytes` |

**Por qué sin temporal:** llenaría el disco de la M1 con videos que quizá no se traigan, y habría que copiarlos y verificarlos otra vez. Lo que entra al archivo sigue pasando sólo por el motor.

**Límite conocido:** pedir el final de un archivo hace que la otra Mac lo lea entero para su SHA-256 (canal §5). Se pide una sola vez por vista previa; con 214 MB no se nota, y con grabaciones de muchos GB el arranque puede tardar más.

**Medido el 23 dic, de la M4 a la M1 por Wi-Fi**, con sus 4 grabaciones (2 a 214 MB, 4K) y sólo lectura: lista en 1.5–2.9 s, primer segundo reproducido a los 3.6–5.1 s, y 1.2–2.4 s para reproducir tras un salto. Instalado en la M4 el mismo día: preparó y ofrece las 4 miniaturas. Instalado en las dos Macs: la M1 ya lee las 4 miniaturas de la M4, cerca de 1 s cada una. El usuario lo vio en ventana el mismo día: miniaturas y vista previa funcionan.

## 11. Traer varias de una vez (23 dic)

Con el mismo proyecto puesto en las 4 grabaciones, «Mover» seguía llevando sólo una a Ingreso. Ahora cada grupo del panel tiene su línea, con su aviso y su botón: «Capturas en M4 · N sin proyecto · **Mover N**» y «En esta Mac · N sin proyecto · **Preparar lote · N**». «Traer N de M4» queda arriba y sólo abre y cierra el grupo; cerrado, el aviso y el botón de esta Mac vuelven al encabezado.

- **«Mover N» toma las que ya tienen proyecto** (elegido aquí o sugerido por devyat) y deja las demás en la lista. Su menú tiene «Copiar y dejar el original». «Mover» en una fila sigue trayendo sólo esa.
- **Un plan por grabación, una revisión y un «Aplicar»** ([`RemoteMove.swift`](../../native/Nuun/Sources/Nuun/RemoteMove.swift)): usa el [recorrido](flow-runner.md) de «Poner al día», sin sus otros pendientes. Una que falla al prepararse lo dice en su fila, con «Reintentar», y se puede quitar con ×. Al cerrar el recorrido se olvidan sus planes.
- **Motor:** `save_all_review` no busca en un disco local el origen de un plan con `origin`; la oferta, los archivos y el manifiesto se comprueban con la otra Mac justo antes de copiar, como en una sola. Dos planes que escribirían el mismo archivo se siguen rechazando.
- **El campo de proyecto ya no se llena solo** con el último proyecto usado: contaría como elegido en «Mover N». Lo elegido se conserva al cerrar y abrir el grupo, pero no al cerrar nüün.

**Usado con grabaciones reales el 23 dic, de la M4 a la M1:** 4 sesiones del 15 dic (5 s a 9 min; 24 archivos, unos 865 MB), con un solo «Aplicar», entre las 3:24 y las 3:28. Los 4 trabajos quedaron en `source_retained`, sin errores, con copia verificada en MEDIA502 y ESSD y su recibo con `origin`. Ocho horas después se releyeron los 24 archivos de MEDIA502 y su SHA-256 coincide con el catálogo; ESSD no estaba conectado y no se releyó. No se midió por separado la velocidad de la red.

Los originales de estas 4 siguen en la M4, y E3 no los libera solo ([por qué](#lo-que-ya-se-había-traído)).

## 12. Liberar en la M4 (E3, 27 dic)

Hecho en código y probado sólo con archivos de prueba. Está instalado en la M1 y en la M4 (`1d9438480035`), que es la que libera. No ha liberado ningún original real.

**Qué ve la persona.** En la M1 nada cambia: «Mover» es la confirmación. En la M4, nüün libera la sesión cuando lee el recibo, lo dice en el panel devyat («Se liberó «clase» de esta Mac · 3 MB. Ya está verificada en M1») y, si nüün no está al frente, con una notificación. Si algo no coincide, la sesión se queda y el panel dice por qué.

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Recordar lo ofrecido | [`remote_release.rs`](../../engine/crates/nuun-media/src/remote_release.rs) `remember`, clave `link-offers` del catálogo | Guarda cada oferta (carpeta, archivos, bytes y fechas). El agente la olvida al retirarla o a los 3 días, y el recibo puede llegar después. Se olvida a los 30 días de que la sesión ya no esté |
| Liberar | `remote_receipts_apply` | Pide `link_sync`, lee los recibos con `app_read` (sólo da los firmados por una Mac emparejada en ese momento) y revisa cada uno. Responde `released`, `backed_up` y `retained` con su motivo |
| Marca de respaldo | clave `remote-backup:<sesión>` | La sesión cuenta como archivada mientras su manifiesto sea el mismo, y su oferta se retira |
| App | `Model.applyRemoteReceipts` | Va antes de publicar ofertas: al abrir nüün, cuando cambia una biblioteca de devyat, con el aviso del agente y al volver al frente (cada 5 minutos como mucho) |

**Qué tiene que cumplirse para borrar.** Con una sola que falle, el original se queda entero:

1. El recibo nombra a esta Mac y una oferta que ella publicó. La carpeta sale de esa oferta, nunca del recibo.
2. Trae exactamente los archivos ofrecidos, y cada uno verificado con el mismo SHA-256 en **todos** los discos requeridos.
3. Los archivos tienen el tamaño y la fecha con que se ofrecieron, y no hay ninguno de más.
4. Se releen completos y dan el SHA-256 del recibo.
5. Ninguna operación sin terminar de esta Mac usa la sesión, y Clipper de esta Mac tampoco. Clipper se vuelve a consultar antes de cada archivo.

Se borra archivo por archivo, con diario (`remote-release:<Mac>:<job>`) y el manifiesto al final. Un corte se retoma donde quedó, sólo si el recibo todavía se puede leer y es el mismo.

**Cuándo no se borra aunque todo coincida:** con «Copiar», y en una Mac que tiene puesto conservar sus originales en Ajustes. En los dos casos sólo se marca como respaldada y deja de estar pendiente.

### Lo que ya se había traído

Las 4 grabaciones del 23 dic no se liberan solas. Sus recibos nombran ofertas de ese día, la nüün que las publicó no las guardaba, y la M1 ya no las muestra para moverlas otra vez. Se pueden quitar a mano en la M4 con «Mover a la Papelera» de cada fila.

### Pruebas

- `cargo test -p nuun-media remote_release`: 10 pruebas con dos Macs simuladas en carpetas temporales. Cubren 12 recibos alterados, un recibo para otra Mac o de una que ya no está emparejada, un original cambiado con el mismo tamaño y fecha, un archivo de más, enlaces, Clipper ocupado o que empieza a usar la sesión a medias, un corte en cinco puntos, «Copiar» y la Mac que conserva sus originales.
- `python3 -m unittest tests.test_stalker_other_mac`: con dos agentes reales en `127.0.0.1`, de la oferta al original liberado; y «Copiar» o una Mac desemparejada no liberan nada.

### Falta

- Mover una sesión real, con el sí del usuario (E4).
- **Ver el aviso entre las dos Macs reales.** Desde el agente 0.24.0, publicar el recibo avisa a la otra Mac un segundo después ([canal §3](../../vendor/nu9ve-core/contracts/nu9ve-link-v1.md#3-pedidos-lista-cerrada)). Lo necesita la Mac que publica, la M1; la M4 ya entiende el aviso desde el 0.17.0. Un aviso puede perderse: por eso siguen los momentos de la tabla.
- Con nüün cerrada en la M4 no se libera nada, igual que no se ofrece.
- Verlo en ventana: el panel y la notificación sólo se han compilado y probado por texto.
