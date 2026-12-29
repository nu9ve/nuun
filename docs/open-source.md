# Abrir nüün

nüün es una app abierta ([decisión del 2026-12-04](https://github.com/nu9ve/inner-core/blob/main/docs/decisiones.md#público-privado-y-negocio)): MIT o Apache-2.0 y releases en GitHub. **Este repo, `nu9ve/nuun`, es público y empieza con una historia nueva** (29 dic 2026), de un solo commit, como el core. La anterior se guarda aparte: no se mezcla con ésta ni se sube aquí. Los commits que citan los documentos escritos antes de ese día son de la historia anterior. Esta página aplica a nüün la lista de [licencias §6](https://github.com/nu9ve/inner-core/blob/main/docs/licensing.md#6-antes-de-hacer-público-nu9vecore) y dice qué falta.

## La lista

| § | Qué | Estado (2026-12-08) |
| --- | --- | --- |
| 1 | Quitar lo personal y lo que describe por dentro a las apps de pago | **En curso.** Las bitácoras se mudaron al repo privado `nu9ve/bitacora`, también la de `STATUS.md` (8 dic). Falta lo demás de [lo personal](#lo-personal-y-lo-privado): nombres de discos y máquinas y lo que describe nove por dentro |
| 2 | Secretos y datos personales en la historia | Hecho el 29 dic: la historia empieza de nuevo. En los archivos de hoy no hay claves, y la posición, la serie del dron y las direcciones de red de los ejemplos y las pruebas son inventadas |
| 3 | `LICENSE` | Hecho: `LICENSE-MIT` y `LICENSE-APACHE`, los mismos del core; sin `NOTICE`. `engine/Cargo.toml` y `pyproject.toml` declaran `MIT OR Apache-2.0`; el README lo dice, junto con que las marcas no entran |
| 4 | Contribuciones | Hecho: [CONTRIBUTING](../CONTRIBUTING.md), con DCO y sin CLA, como el core |
| 5 | Licencias de las dependencias | Rust: `engine/deny.toml` con las reglas del core; `cargo deny --manifest-path engine/Cargo.toml check licenses bans sources` pasa. En Windows, Acerca de abre las licencias de los crates, la biblioteca estándar de Rust y los paquetes de .NET (28 dic). En la Mac falta esa lista y revisar los paquetes de Swift |
| 6 | Que compile sin la máquina del usuario | Rutas `~/code` y enlaces a repos hermanos resueltos el 2026-12-08 (abajo). Falta revisar que el README baste para compilar desde cero |
| 7 | Releases firmadas | Falta: Developer ID y notarización, que se contratan antes de la primera release pública ([release](release.md)) |

## Lo personal y lo privado

Recuento sobre `HEAD` sin `vendor/`, el 2026-12-04:

- **Bitácoras de operación:** decidido por el usuario el 2026-12-04, van a `apps/nuun/` del repo privado [`nu9ve/bitacora`](https://github.com/nu9ve/bitacora), donde sí se admiten entradas fechadas y datos de la persona. Ya se mudaron `PLAN.md`, `docs/releases/` (las dos bitácoras y los dos cierres locales), los dos `docs/suite-report-*` y `docs/contracts/next-sessions.md`; sus enlaces desde aquí apuntan a ese repo. **`docs/STATUS.md` hecho el 2026-12-08:** su estado por área, límites y las últimas entregas se quedan aquí; la cadena de builds, las secciones de evidencia y las entregas anteriores pasaron a la [bitácora](https://github.com/nu9ve/bitacora/blob/main/apps/nuun/releases/status-log-2026-11-22_2026-12-08.md). Quedan además nombres de discos y máquinas en `docs/CONTEXT.md` y en varios `docs/features/*`.
- **Rutas `~/code`**, resuelto el 2026-12-08: quedan sólo el orden de búsqueda de los checkouts (`AGENTS.md`, `docs/README.md`) y la carpeta por omisión de Acumulados (`storage-map.md`, `AccumulationsView.swift`). La decisión de enlaces sólo las admite en el orden de búsqueda de los checkouts, como el de `sync-core.sh` en `AGENTS.md`. Las de `AccumulationsView.swift` y su traducción son la carpeta por omisión de una función y se quedan.
- **Enlaces relativos a repos hermanos**, resuelto el 2026-12-08: los 22 de Clipper, devyat, Kyū y Atlas pasaron a su URL de GitHub; no quedaban de nove ni de curado. En GitHub los relativos no llevaban a ningún lado. Para Clipper, Kyū y curado (abiertas) pasan a su URL; para nove (de pago), sólo el nombre.
- **Apps de pago por dentro:** nove aparece en código y pruebas como la app con la que nüün se integra (su socket, sus índices en los discos, su buzón de misiones). Nombrarla está permitido; los comentarios `origen: nove apps/windows/…` y el `docs/platforms/rust-engine.md` describen además su código por dentro.
- **Enlaces a repos privados:** `inner-core` (27) y `core-history` (40) se quedan, como en el core: quien no tenga acceso ve un 404, no un dato. devyat se abre (decisión del 7 dic), así que sus enlaces se quedan con su URL.
- **Fixtures con nombres reales:** `QASnapshots.swift` y `ProtocolTests.swift` usan MEDIA502 como nombre de disco ficticio.

## Decisiones abiertas

1. ~~Si devyat se abre~~: se abre (7 dic); sus enlaces se quedan.
