# Especificación funcional, de datos y de interacción — `tv-prototype.html`

**Versión:** 1.0 (Integración con datos reales)\
**Archivo de referencia:** `tv-prototype.html`\
**Audiencia objetivo:** Programador frontend / integrador de TV app

---

## 1. Propósito y alcance

Este documento describe con detalle qué debe mostrarse en cada contenedor de `tv-prototype.html`, de dónde proviene cada dato real, cómo resolver campos ausentes (especialmente en películas donde el backend solo entrega títulos) y cómo deben comportarse los tres modos de entrada:

1. **Control remoto / D-pad / teclado físico** (navegación por zonas, pulsación corta vs. larga, zapping numérico y escritura directa en búsqueda).
2. **Touchscreen** (drag con inercia en cilindro 3D, tap para abrir detalle, acceso al menú lateral desde el borde izquierdo).
3. **Mouse** (hover/borde izquierdo para menú lateral, click con sincronía de foco, drag en WebGL).

---

## 2. Principios de resiliencia ante datos incompletos

El backend actual tiene limitaciones conocidas:

* **Películas:** puede entregar únicamente `title` (y eventualmente `id`, `year` o `posterUrl`), sin sinopsis, director, reparto, capítulos ni ratings.
* **Regla general de renderizado:**
  * Nunca inventar metadatos ni mostrar placeholders falsos como si fueran datos reales.
  * Si un campo opcional es `null`, `undefined` o `""`, ocultar su chip/bloque o aplicar el fallback explícito definido en este documento.
  * Si `posterUrl` existe, priorizarlo sobre los gradientes/colores WebGL; si no existe, usar `color` (RGB normalizado `0..1`) o un gradiente determinístico derivado del `id`/`title`.

---

## 3. Contratos de datos (Backend → Frontend)

### 3.1 Perfil y sesión (`UserProfile`)

```json
{
  "id": "usr_carlos",
  "name": "Carlos",
  "initials": "C",
  "isOnline": true,
  "preferences": {
    "cylinder3D": true,
    "defaultLang": "Español Latino",
    "defaultSub": "Español",
    "defaultRes": "4K HDR"
  }
}
```

### 3.2 Categoría IPTV (`Category`)

```json
{
  "id": "deportes",
  "label": "Deportes",
  "count": 4
}
```

* Categorías reservadas en frontend: `todos` y `favoritos` (calculadas o devueltas por el backend).

### 3.3 Canal IPTV (`Channel`)

| Campo | Tipo | Req. | Descripción y uso en UI |
| :--- | :--- | :--- | :--- |
| `id` | `string \| number` | Sí | Clave única, historial (`recentChannelIds`) y fallback de zapping |
| `num` | `string` | Sí | Número de canal (`"101"`, `"103"`), prioridad 1 en zapping numérico |
| `logo` | `string` | Sí | Sigla corta (`"ESPN HD"`), mostrada en lista, home y preview |
| `cat` | `string` | Sí | Slug de categoría para filtrado |
| `title` | `string` | Sí | Título del programa actualmente en emisión |
| `prog` | `number` | No | Porcentaje `0–100` de avance del programa (default `0`) |
| `ends` | `string` | No | Hora/texto de fin (ej. `"Termina 22:15"`). Si falta, omitir |
| `next` | `string` | No | Siguiente programa (ej. `"Post-Partido (22:15)"`). Si falta, ocultar línea |
| `fav` | `boolean` | No | Estado favorito (persistir en backend o `localStorage`) |
| `streamUrl` | `string` | Sí\* | URL HLS/DASH/RTSP para el reproductor real |
| `quality` | `string` | No | Ej. `"HD 1080p60"` (fallback en preview) |
| `audioLang` | `string` | No | Ej. `"Español"` (fallback en preview) |

### 3.4 Ítem VOD (`VodItem` — Películas y Series)

| Campo | Tipo | Req. | Descripción y uso en UI |
| :--- | :--- | :--- | :--- |
| `id` | `string \| number` | Sí | Identificador único y clave de caché para WebGL/detalles |
| `title` | `string` | Sí | Título principal, filtro de búsqueda y cálculo de *Títulos similares* |
| `isSeries` | `boolean` | Sí | `true` para series, `false` para películas |
| `year` | `string` | No | Año o rango (`"2014"`, `"2022–"`). Si falta, ocultar badge |
| `imdb` | `string \| number` | No | Puntaje IMDb. Si falta, ocultar chip |
| `rt` | `string` | No | Puntaje RT. Si falta, ocultar chip |
| `syn` | `string` | No | Sinopsis. Si falta, ocultar párrafo o mostrar `"Sin descripción disponible."` |
| `progress` | `number` | No | Porcentaje `0–100` para *Seguir viendo* y barra del reproductor |
| `resumeLabel` | `string` | No | Ej. `"1h 54m / 2h 49m"`, `"T1 E3 · 38m"`, `"Nueva"` |
| `posterUrl` | `string` | No | Imagen vertical/horizontal real. Prioridad sobre `color` |
| `color` | `[number, number, number]` | No | RGB `0–1` para shader WebGL y degradados de respaldo |
| `streams` | `VodStreamConfig` | Sí\* | Listas de `langs`, `subs`, `resolutions` y `playbackUrl` |

---

## 4. Especificación visual y de contenido por zona

### 4.1 Barra superior (`#topBar`)

* **Izquierda:** `#btnHome` (icono casa). Acción: `switchSection("home")`.
* **Derecha:**
  * `#btnSearch`: icono lupa + `"Buscar"` + icono mic. Acción: `openSearchModal()`.
  * `#btnSettings`: icono engranaje. Acción: `openSettingsModal()`.
  * `#profileChip`: avatar con iniciales + nombre del perfil.
  * `.clock-status`: `#clockLabel` (`HH:MM` actualizado periódicamente) + icono de red (reflejar estado online/offline si aplica).

### 4.2 Menú lateral auto-ocultable (`#leftEdgeCue` + `#sideNav`)

* **Borde izquierdo (`#leftEdgeCue`):** franja táctil/hover de \~26px de ancho.
  * Mouse: abrir al entrar en `x <= 12px` o sobre `#leftEdgeCue`.
  * Touch: `pointerdown` abre `#sideNav`.
* **Drawer (`#sideNav`):** 3 botones (`data-section="live"`, `"movies"`, `"series"`).
  * Resaltar sección activa con `.active-section`.
  * Al seleccionar una sección: navegar y cerrar `#sideNav`.
  * Al tocar fuera del menú (en puntero/touch): cerrar `#sideNav` y restaurar `state.zone` coherente.

### 4.3 Vista Home (`#homeView`)

* **Cabecera:** pill `"HOME · CONTINUAR VIENDO"` y texto `"ATAJO DIRECTO A TU ACTIVIDAD"`.
* **Bloque 1 — `#homeResumeGrid` (4 tarjetas):**
  * Origen: últimos VOD con `progress > 0` (mezcla de películas y series).
  * Contenido por tarjeta: poster/gradiente, badge `PELÍCULA`/`SERIE`, `title`, barra `progress`, `resumeLabel`, `%`.
  * Acción: abre `#vodDetailView`.
* **Bloque 2 — `#homeRecentChannelsGrid` (3 tarjetas):**
  * Origen: `recentChannelIds` resueltos contra `CHANNELS`.
  * Contenido por tarjeta: `logo · num`, badge `★ EN VIVO` / `EN VIVO`, `title`, barra `prog`, `ends`, `%`.
  * Acción: sintoniza el canal en `live`.
* **Bloque 3 — `#homeShortcutsGrid` (4 tarjetas):**
  * `TV en vivo · Todos`, `Canales Favoritos`, `Catálogo Películas`, `Catálogo Series`.

### 4.4 Vista TV en vivo (`#liveView`)

* **Cajón de categorías (`#categoryDrawer`):** lista de categorías con `count-badge`. Visible cuando `state.activeCategoryId === null`.
* **Panel de canales (`#channelPane` / `#channelList`):** visible cuando hay categoría activa.
  * Cabecera: categoría activa en mayúsculas + `N CANALES`.
  * Fila: `num`, `logo`, `title` (con `★` si `fav`), barra `prog`, `EN VIVO`, `prog% · ends`.
  * Estado vacío (ej. Favoritos sin elementos): mensaje claro indicando cómo marcar favoritos.
* **Panel derecho (`#rightPane`):**
  * **Preview (`preview-box`):** montar `<video>` / player HLS/DASH real detrás de los overlays (`.preview-pills` con `EN VIVO`, `quality`, `audioLang` y `.preview-pitch` con `logo · CANAL num` y `title`).
  * **Detalle (`detail-card`):** `title`, `#favIndicator`, `#detailProgramMeta`, botones `#btnFullscreen` y `#btnToggleFav`, y `#nextProgramText`.

### 4.5 Vista Catálogo VOD WebGL (`#vodView`)

* **Cabecera:** `#vodSectionBadge` (`PELÍCULAS · MÁS VISTAS` / `SERIES · MÁS VISTAS`), `#vodFilterPill` (solo si `searchQuery` no está vacío), `#vodModeHint`.
* **Canvas (`#webglCanvas`):**
  * Renderiza cilindro 3D (`cylinder3D === true`) o grilla plana (`false`).
  * Drag (`pointerdown`/`pointermove`/`pointerup`): mueve `orbitCol` con inercia y pausa el resorte mientras se arrastra.
  * Tap/click corto (`movedDist < 10px`): abre `#vodDetailView`.
* **HUD inferior:** `#vodActiveTitle` con el ítem seleccionado actual.

### 4.6 Vista Detalle Inmersivo (`#vodDetailView`)

* **Cabecera:** badge `PELÍCULA`/`SERIE`, `year` (si existe), `#btnBackToCatalog`.
* **Columna izquierda:**
  * `#detailTitle`.
  * `#detailRatings`: chips `IMDb` y `RT` solo si existen.
  * `#detailSynopsis`: si no hay sinopsis real, ocultar o mostrar texto neutro.
  * Botones: `#btnPlayDetail` y `#btnFullscreenDetail`.
  * Selectores (`#selLang`, `#selSub`, `#selRes`): ciclan opciones reales del ítem y actualizan el stream activo.
* **Columna derecha (`#detailPlayerPane`):** reproductor embebido con estado play/pause, barra `progress`, `resumeLabel`, y modo `fullscreen-player` (`100vw × 100vh` sin cromos).
* **Franja inferior (`#detailBottomRelated`):**
  * **Series:** `"Otras partes y series relacionadas"` (hasta 4 tarjetas de `SERIES` excluyendo la actual).
  * **Películas (limitación de backend):** `"Títulos similares"` calculados en cliente por coincidencia de palabras/prefijos sobre `MOVIES` (hasta 4 tarjetas).

### 4.7 Modales (`#searchModal`, `#infoModal`)

* **Búsqueda (`#searchModal`):**
  * Título contextual según sección.
  * `#btnVoiceSim`: conectar a Web Speech API / STT nativo del TV si está disponible.
  * `#searchQueryDisplay` y `#searchMatchCount`.
  * `#kbdGrid`: grilla `A–Z`, `Ñ`, `⌫`, `␣`, `LIMPIAR`.
  * **Teclado físico:** con `state.zone === "search"`, `A–Z`/`Ñ` ingresan directo, `Space` inserta espacio, `Backspace` borra, `Escape` cierra.
* **Ajustes (`#infoModal`):**
  * Alternar `cylinder3D` (persistir en `preferences`).

---

## 5. Reglas de interacción y precedencia

1. **Zapping numérico (`0–9`):** fuera de `search`, acumula hasta 4 dígitos con debounce de `900 ms`, muestra toast `Canal X_` y busca por `num` (fallback `id`).
2. **Pulsación corta vs. larga (`820 ms`):**
   * `channelList` + `Enter` largo: alterna `fav` y persiste.
   * `search` + direcciones largas: candidatos (`↑`, `→`), borrar palabra (`←`/`Backspace`), espacio (`↓`/`Enter`).
3. **Sincronía de `#focusRing`:** todo evento de mouse/touch que active un elemento debe actualizar `state.zone` y su índice antes de `renderFocusStates()`.
4. **Precedencia de `Escape` / `Backspace`:** `detailFullscreen` → `detail` (volver a catálogo) → `sidebarOpen` (cerrar) → `channelList` (volver a categorías) → `section !== "home"` (volver a `home`).

---

## 6. Checklist de aceptación para QA

* \[ \] Películas sin metadatos muestran `#detailBottomRelated` como `"Títulos similares"` sin errores ni textos inventados.
* \[ \] Drag táctil/mouse en `#webglCanvas` no dispara `openImmersiveDetail` al soltar tras arrastrar `>= 10px`.
* \[ \] Teclear `103` en `live` o `vod` sintoniza el canal `103` tras `900 ms`.
* \[ \] Con `#searchModal` abierto, teclear `dune` filtra el catálogo sin disparar zapping numérico.
* \[ \] Abrir `#sideNav` con mouse (borde izquierdo) o touch (tocar `#leftEdgeCue`) permite cambiar entre `live`, `movies` y `series`.
* \[ \] Salir de `fullscreen-player` con `Escape`/`Backspace` restaura el detalle sin perder el foco.