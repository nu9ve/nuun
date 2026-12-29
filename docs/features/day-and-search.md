# Jornadas, buscar por lo dicho y pendientes de la lista del 26 dic

**26 dic 2026.** Jornadas J1 y J2 están instaladas en la M1 y la búsqueda B1 también (27 dic); lo demás es propuesta, salvo donde se indica.

## 1. Vista por jornada

**J1 y J2 instaladas en la M1 (26 dic); J3 es propuesta.** Todo lo que se grabó en una salida, junto: cámara, dron, devyat, audio y notas.

### Lo que dice el catálogo de la M1

Leído el 26 dic, sólo conteos:

- **52 días con fecha.** 39 tienen una sola fuente y 10 tienen devyat junto con otra (7 con cámara). El 26 dic se habían contado 55 y 12 con otro criterio; valen estos.
- **Un día no es un proyecto.** 12 de los días tienen dos o más. En los 10 días con devyat y otra fuente, sólo en 5 comparten proyecto. Por eso se asigna por bloque, nunca el día completo sin mirar.
- **Todo lo guardado ya tiene proyecto,** porque el ingreso lo exige. Asignar sirve para lo que aún no se guarda: sesiones de devyat, notas y la tarjeta conectada. Hoy no hay ninguna sesión sin guardar.
- **Pocos bloques:** juntando lo seguido de una fuente y proyecto (hueco de hasta 30 minutos), un día típico tiene 2 y el más cargado 8.
- **Seis horas de hueco** separan bien las salidas: quedan 64 y sólo 4 cruzan la medianoche.
- **1,375 de 6,502 elementos no tienen hora** (videos sueltos, entregas y algunos clips). No se les inventa.
- **Los relojes no siempre dicen su huso.** Las fotos del dron, casi todo el material, traen hora sin huso; 736 de 4,954 caen entre las 20:00 y las 6:00. Pueden ser vuelos de noche o un reloj mal puesto: el catálogo no permite saberlo.

### Cómo se ve

Biblioteca → Jornadas, fija a la ventana y con scroll por panel ([`DaysView.swift`](../../native/Nuun/Sources/Nuun/DaysView.swift)):

- **Izquierda, las salidas:** fecha, horas, fuentes y proyectos, de la más reciente a la más vieja. Un punto marca las que tienen algo sin proyecto. Filtros: todas, sin proyecto y por proyecto. Al pie, cuántos archivos respaldados no dicen su hora; no se colocan en ninguna salida.
- **Centro, la línea de tiempo:** un carril por fuente y un bloque por tramo seguido, con el color de su proyecto y su nombre en la leyenda. Lo que falta por asignar va con borde punteado. Los bloques que se encimarían van uno bajo otro.
- **Abajo, lo elegido:** miniaturas (del disco de respaldo sólo si está conectado), horas, proyecto y si ya está respaldado. ⌘ y ⇧ eligen varios. De ahí se va a Archivos, a la Bandeja o a Ingreso.
- **Asignar** sólo aparece con algo que no está guardado, y «Deshacer» lo regresa como estaba.

### Reglas

- **Salida:** todo lo que se grabó sin un silencio de más de 6 horas. Si cruza la medianoche, se queda en el día en que empezó.
- **Bloque:** la misma fuente, el mismo proyecto y pausas de hasta 30 minutos. Cada sesión de devyat es el suyo.
- **Notas:** se unen a la salida más cercana si están a 2 horas o menos. Nunca crean una salida ni la alargan. Una nota ya revisada sin proyecto no pide nada.
- **Sugerencia:** lo que propone el manifiesto; si no, la sesión de devyat de esa hora, con la regla de Ingreso ([`day_projects.rs`](../../engine/crates/nuun-media/src/day_projects.rs)); si no, el bloque más cercano de la salida. Con dos proyectos distintos igual de cerca, ninguna.
- **Hora:** una sin huso se toma como la de esta Mac y el detalle lo dice. Un reloj anterior a 2001 o en el futuro cuenta como sin hora. Las entregas no son parte de una salida.
- **Duración de una sesión guardada:** el respaldo no la dice. Sale de las bibliotecas ya leídas; si no se sabe, se marca sólo cuándo empezó.

### La tarjeta conectada

- «Leer» suma sus clips a la línea; es la misma lectura de Ingreso y no copia ni borra. Un borrador que ya había en Ingreso se conserva.
- Un clip que ya está en el respaldo (mismo nombre e instante) no se repite; se cuenta en la ayuda del botón.
- Asignar un bloque escribe el proyecto en los clips de Ingreso, en memoria, y anula un plan ya revisado, igual que al editarlos allá.
- «Preparar en Ingreso» abre la tarjeta completa con esos clips seleccionados. El plan cubre toda la tarjeta y se revisa en Ingreso.

### El motor

| Método | Qué hace |
| --- | --- |
| `days` | Lee el catálogo, las notas y las bibliotecas de devyat, y recibe los clips de la tarjeta. Responde las salidas con sus bloques. No lee discos de respaldo ([`days.rs`](../../engine/crates/nuun-media/src/days.rs)) |
| `day_previews` | Hasta 12 miniaturas de un disco conectado; sólo al elegir un bloque |
| `capture_tags_restore` | Regresa el proyecto de unas sesiones a como estaba, todas o ninguna. Si alguna cambió después, falla con `tag_changed` |

Asignar usa lo que ya había: `save_capture_tags` para las sesiones e `items_annotate` para las notas.

### Fases

| Fase | Qué entra | Estado |
| --- | --- | --- |
| **J1 · Ver y asignar lo pendiente** | La sección, y asignar proyecto a sesiones de devyat sin guardar y a notas, con deshacer | Instalada en la M1 (26 dic) |
| **J2 · La tarjeta conectada** | Sus clips en la línea y «Preparar en Ingreso» con el proyecto de cada bloque | Instalada en la M1 (26 dic) |
| **J3 · Corregir** | Partir o unir salidas a mano, y ajustar la hora de una fuente sólo para esta vista, sin tocar los archivos | Propuesta |

### Límites

- No mueve ni renombra lo archivado: eso es [renombrar](../contracts/media-naming-v1.md), con su propio plan. Sus bloques muestran el proyecto y abren el elemento.
- Abrir la sección no lee discos de respaldo ni tarjetas.
- «Deshacer» dura mientras la sección está abierta.
- En Windows sigue las mismas reglas (27 dic), vista en QA con datos inventados. Al asignar una sesión sin país usa el de Ingreso o, si no hay, el del resto de la salida. Allí la sección tampoco tiene atajo propio.

### Qué falta comprobar

Una salida real vista por el usuario, asignar a una sesión y a una nota reales, y leer una tarjeta de verdad desde Jornadas. Hasta ahora: pruebas con catálogos temporales, el recorrido de asignar y deshacer contra el motor en un estado temporal, y las pantallas con datos inventados.

## 2. Buscar por lo que dijiste

**B1 y B2 instaladas en la M1 (27 dic); B3 es propuesta.** Escribir una palabra o una frase y llegar al video y al minuto donde se dijo.

### Cómo funciona

Biblioteca → **Lo dicho**, fija a la ventana y con scroll por panel ([`SpeechView.swift`](../../native/Nuun/Sources/Nuun/SpeechView.swift)):

- **Arriba,** el campo de búsqueda y los filtros: todo, videos o notas; proyecto y fecha. Al pie, cuánto se puede buscar, para que un resultado vacío no engañe.
- **Izquierda, los resultados** por video o nota, lo más nuevo primero, con cada frase, su minuto y lo buscado resaltado.
- **Derecha, el video** en ese minuto, en pausa, y toda su transcripción. Picar una línea reproduce desde ahí.
- **Acciones:** «Copiar al SSD» trae el video completo con la entrega de Archivos; «Ver en Jornadas» abre su salida; una nota se abre en la Bandeja.
- **Con el disco desconectado** se busca y se lee igual, y dice qué disco conectar. Al expulsar un disco, la vista suelta el video.

### Reglas

- No importan acentos ni mayúsculas, y una palabra encuentra las que empiezan igual («batería», «baterías»). Varias palabras deben estar en el mismo tramo o en el siguiente. Entre comillas, la frase exacta.
- Busca palabras, no ideas, y encuentra lo que el modelo escribió: un nombre mal transcrito no sale bien escrito.
- Las transcripciones no dicen quién habla. Busca todo lo que se oye, no sólo tu voz.
- Un video sale una vez, con la versión más nueva que tenga habla, esté en MEDIA o en la caché de Clipper. Si otra tiene al menos 30 % más palabras y 5 más, gana ésa.
- Un video de la caché entra sólo si nombre y tamaño corresponden a un único archivo respaldado. El nombre vale como se grabó o como quedó en el respaldo.
- El índice (`speech-index.sqlite3`, en la carpeta de estado de nüün) es local, aparte del catálogo, y se puede borrar: se rehace solo. No viaja con la cuenta, y ni otra app ni un asistente lo leen por el motor: abrirlo es la misma decisión pendiente que con las notas. Las notas no se copian ahí; se leen al buscar.
- Se pone al día al abrir la vista, a lo más cada diez minutos, o con su botón. Sin Clipper o sin MEDIA, lo ya leído se conserva.

### Los métodos del motor

`speech_search` y `speech_lines` son lecturas de una sola vez y `speech_refresh` escribe sólo el índice ([`speech.rs`](../../engine/crates/nuun-media/src/speech.rs)). La lista de la caché la da Clipper con `clipper library transcripts-cached --json` ([contrato](../contracts/clipper-transcripts-v1.md#4-la-caché-27-dic-2026)); nüün no recorre esa carpeta por su cuenta.

### Qué encuentra en la M1

Con una copia del catálogo real, el 27 dic: **293 videos con texto (11.8 h) y 63 notas**, de 1,481 videos respaldados. Leerlo la primera vez tomó 2.8 s y volver a comprobarlo, 1.5 s, con los motores instalados; el índice pesa 3 MB y cada búsqueda respondió en 0.1 s o menos. MEDIA sólo guarda la transcripción de 4 videos: **casi todo sale de la caché de Clipper, que vive en el disco interno y no tiene respaldo.**

El diseño también leía los proyectos vivos de Clipper. Se dejó fuera: sus 25 transcripciones ya están en la caché, y el texto coincide en las 24 de videos respaldados. Si algún día Clipper deja corregir el texto sólo en el proyecto, habrá que sumarlos.

### Qué falta probar

Usarla en ventana con datos reales, copiar un video de verdad desde ahí y expulsar el disco con el video abierto.

En Windows está desde el 27 dic, vista en QA con videos y notas inventados. Ahí no hay Clipper: sólo se busca en lo que ya esté transcrito en MEDIA, y la página lo dice. Un formato que Windows no reproduce deja la transcripción a la vista, sin video. Falta ahí lo mismo que en la Mac, y un video HEVC.

### Fases

| Fase | Qué entra |
| --- | --- |
| **B1 · Buscar y ver** | Instalada en la M1: el comando de Clipper, el índice, la sección, el video en su minuto y «Copiar al SSD» |
| **B2 · No perderlas** | Respaldar en MEDIA lo transcrito que sólo está en la caché, con revisión antes ([cómo funciona](#b2-respaldar-las-transcripciones)). Instalada en la M1 el 27 dic. Cambia lo decidido el 7 nov, que la caché no se respalda |
| **B3 · Cubrir más** | Elegir videos respaldados sin transcripción y transcribirlos en la Mac; sacar sólo el fragmento |

### B2: respaldar las transcripciones

**Instalado en la M1 el 27 dic; falta la primera copia real.** Copia a MEDIA lo que Clipper transcribió y hoy sólo existe en su caché del disco interno. Se revisa antes, se verifica al copiar y no se borra nada. Entran los dos grupos, por decisión del usuario.

**Qué hay en la caché de la M1** (27 dic, sólo conteos; «con habla» es que tiene palabras, no sólo sonidos como «[música]»):

| Grupo | Videos | Horas | Versiones | Archivos | Tamaño |
| --- | --- | --- | --- | --- | --- |
| Con ficha: el video está en el catálogo | 264 | 11.7 | 355 | 2,079 | 63 MB |
| Sin ficha: el catálogo no conoce el video | 139 | 13.5 | 154 | 879 | 62 MB |

Otras 131 versiones no tienen habla. Los videos sin ficha se cuentan por nombre y tamaño; el diseño contó 150 por la huella de Clipper. En ese conteo, 72 estaban en MEDIA502 desde antes de nüün y 78 no aparecieron en su índice del 2 nov, así que de algunos quizá sólo quede el texto.

**Qué se copia**

- **Todas las versiones con habla,** no sólo la más nueva: en algunos videos trae bastante menos palabras que una anterior.
- **La carpeta completa de cada versión:** transcripción, subtítulos, respuesta del servicio y `metadata.json`, que dice con qué modelo se hizo.
- **No se copia** lo que no tiene habla, ni el resto de la caché (renders, media, análisis). La revisión dice cuántas quedaron fuera.

**Dónde queda,** dentro del área que ya existe:

```text
004_datos/clipper/transcripts/AAAA/MM/<clip archivado>/versiones/<motor>-<huella>/   con ficha
004_datos/clipper/transcripts/sin-ficha/<nombre>-<huella>/<motor>-<huella>/          sin ficha
```

La carpeta depende sólo de la versión, así que repetir el respaldo no duplica ni renombra. Lo que guarda el cierre de un proyecto sigue en la carpeta del clip.

**Cómo se revisa** ([`SpeechBackupView.swift`](../../native/Nuun/Sources/Nuun/SpeechBackupView.swift))

1. El pie de Lo dicho dice en cuántos videos lo transcrito está sólo en esta Mac y ofrece «Respaldar…». «Poner al día» muestra la ficha «Transcripciones · N», fuera del lote: cuenta como una sola revisión. Inicio pregunta a Clipper a lo más cada hora. Nunca se copia solo.
2. La hoja muestra los dos grupos, marcados, con videos, horas y tamaño, y el disco destino con su espacio. Los que tienen ficha van por mes.
3. Se quita un video, un mes o un grupo. «Leer» abre todo el texto, y si hay varias versiones se elige cuál leer; se copian todas.
4. «Copiar a MEDIA» verifica cada archivo con SHA-256 y deja recibo. Se puede pausar: lo verificado queda con su recibo y deja de ofrecerse.

**Cuál manda en Lo dicho.** Antes ganaba siempre la de MEDIA, y con el respaldo eso escondería una posterior. Ahora se miran juntas MEDIA y la caché: gana la más nueva con habla, salvo que otra tenga al menos 30 % más palabras y 5 más.

**El motor** ([`speech_backup.rs`](../../engine/crates/nuun-media/src/speech_backup.rs))

| Método | Qué hace |
| --- | --- |
| `speech_backup_plan` | Lectura: qué versiones con habla faltan en el respaldo, por video, y el espacio libre |
| `speech_backup_text` | Lectura: el texto de una versión, pedida por su id y nunca por una ruta |
| `speech_backup` | Copia las versiones elegidas. Si una cambió desde la revisión, falla con `source_changed` |

Los archivos y sus huellas los da `clipper library transcripts-cached --files` ([contrato](../contracts/clipper-transcripts-v1.md#4-la-caché-27-dic-2026)).

**Comprobado.** Con una copia del catálogo real y un respaldo de prueba, ya borrados: la revisión tomó 2.8 s, y copiar los 403 videos (509 versiones, 2,958 archivos, 125 MB), 56 s en el disco interno. En un disco externo puede tardar varios minutos. Al repetir no quedó nada por copiar, y la caché siguió intacta. Al sumar la regla nueva, una palabra de prueba pasó de 112 a 117 videos.

**Qué falta probar.** La primera copia a MEDIA502, que hace el usuario desde la hoja; pausarla de verdad; y Windows, que no tiene esta hoja.

**Lo que no resuelve**

- Lo «sin ficha» queda a salvo, pero no sale en Lo dicho hasta que su video esté en el catálogo.
- Borrar una transcripción en Clipper no borra su copia en MEDIA.
- Devolver lo guardado a la caché de una Mac nueva queda fuera. Se guarda la carpeta completa para poder hacerlo; falta comprobar que Clipper la acepte.
- Cada Mac tiene su caché. La de la M4 no se ha mirado.

## 3. Lo que depende de otra pieza

| Pedido | Qué falta | Dónde empieza |
| --- | --- | --- |
| Ofrecer grabaciones con nüün cerrada | Que el agente despierte el motor (`serve`) para responder. El [rumbo](https://github.com/nu9ve/inner-core/blob/main/docs/projects-pages-flows-next.md) ya permite lanzarlo con autorización | Core, agente |
| Notas dentro de «Poner al día» | **Instalado en la M1 (26 dic):** la ficha «Notas · N» abre la Bandeja en [modo revisión](product-flows.md#revisar-notas) | nüün |
| Traer, bajar o subir repos desde el teléfono | [P2](code-projects.md#8-hacia-navi-y-las-otras-máquinas): pedidos desde Navi, con confirmación en la Mac | Navi y nüün, después de P1 |

## 4. Orden recomendado

1. Editor de flujos, [F1 y F2](flow-editor.md#5-fases).
2. Notas en «Poner al día»: instalado en la M1 el 26 dic.
3. Vista por jornada: J1 y J2 instaladas en la M1 el 26 dic; [J3](#fases) después.
4. Buscar por lo dicho: [B1](#2-buscar-por-lo-que-dijiste) instalada en la M1 el 27 dic. [B2](#b2-respaldar-las-transcripciones), también; falta la primera copia real, y hasta entonces casi todo lo que encuentra está en una caché sin respaldo.
5. Ofertas con nüün cerrada y pedidos desde Navi, cuando el core y Navi tengan su parte.
