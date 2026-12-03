<p align="center"><img src="docs/logo/picatron-256.png" width="128" alt="Logo de Picatron" /></p>

# Picatron

Visor y organizador de imágenes de escritorio inspirado en Picasa, hecho en **.NET 8** con **Avalonia UI**.
Pensado para Windows; el núcleo también funciona en macOS y Linux.

![Galería](docs/galeria.png)

## Qué hace

### Biblioteca
- **Indexa las unidades del equipo** (o solo las carpetas que elijas) en segundo plano, saltándose carpetas de
  sistema, programas y desarrollo (`Windows`, `AppData`, `node_modules`, `bin`, `.git`…; la lista se edita en Ajustes).
- **Arranque instantáneo**: el índice se guarda en disco y al abrir solo se comprueban las diferencias.
- **Vigila las carpetas**: lo que se copie, renombre o borre desde fuera aparece solo.
- **Árbol de unidades** con solo las carpetas que tienen imágenes y su número.
- **Formatos**: JPG, PNG, GIF, BMP, WebP e ICO; en Windows también **HEIC/HEIF, AVIF, TIFF, RAW** de cámara
  (DNG, CR2, CR3, NEF, ARW…) y **vídeos** (MP4, MOV, MKV, AVI…), con las miniaturas del sistema
  (dependen de los códecs instalados, p. ej. «Extensiones de imagen HEIF» de Microsoft Store).

### Galería
- Mosaico tipo Pinterest **virtualizado**: muestra decenas de miles de imágenes con memoria estable.
- Cuatro tamaños, **orden** por fecha, nombre (natural), tamaño o carpeta, y **línea de tiempo** por meses.
- **Búsqueda** por nombre, carpeta o etiqueta y **filtros** por fechas, peso y forma.
- **Catálogos**: recientes, capturas, favoritas, por valoración, por etiqueta, por año, por formato y **álbumes**.
- **Valoración** (0–5 ★), **favoritas** y **etiquetas**, que siguen a la imagen si se renombra o mueve.
- Orientación EXIF respetada: las fotos del móvil se ven derechas.

### Acciones (sobre una o muchas imágenes)
- Girar **sin pérdida** (JPEG: solo cambia la etiqueta de orientación), copias redimensionadas, renombrar en lote,
  mover, copiar/pegar, **arrastrar** a una carpeta del árbol o a otras aplicaciones, exportar a carpeta o ZIP,
  imprimir, **limpiar metadatos** (GPS, cámara, fechas) y enviar a la papelera.
- **Deshacer** (Ctrl+Z) para girar, renombrar, mover, copias, ediciones, álbumes y limpieza de metadatos.
- **Duplicados**: huella perceptual que agrupa copias iguales o casi iguales y propone cuáles sobran.
- **Editor** no destructivo: recorte con proporciones, brillo, contraste, saturación y ajuste automático;
  guarda una copia nueva.
- **Ver en el mapa** (OpenStreetMap) las fotos con ubicación GPS.

### Visor
- Zoom con la rueda y arrastrar para moverse, doble clic 1×/2×, pantalla completa, **presentación**,
  panel con los datos de la foto (cámara, exposición, GPS…) y **comparar** dos imágenes lado a lado.

### Análisis de archivos
- **Cabecera** (formato real por su firma, campos y estructura de bloques) y **metadatos** (EXIF, textos PNG, XMP…).
- **Modo dev**: hallazgos raros en metadatos, **mensajes ocultos** en los bits bajos (LSB) y en los coeficientes
  DCT de JPEG (prueba de JSteg), **contenido incrustado** (ejecutables, ZIP, RAR, PDF, scripts, datos tras el final),
  mapa de **entropía**, **textos** del archivo, SHA-256 e informe en HTML y JSON.

## Atajos de teclado

| Tecla | Acción |
|---|---|
| Clic · Ctrl+clic · Mayús+clic | Seleccionar · añadir/quitar · rango |
| Flechas · Inicio/Fin | Moverse por la galería (Mayús amplía la selección) |
| Intro · doble clic | Abrir en el visor |
| Ctrl+A · Esc | Seleccionar todo · quitar selección / cerrar |
| Ctrl+F | Buscar |
| Ctrl+Z | Deshacer |
| Ctrl+C · Ctrl+V | Copiar archivos · pegar en la carpeta elegida |
| Supr · F2 | Enviar a la papelera · renombrar |
| 0–5 · F | Valoración · favorita |
| Visor: ← → · Espacio · I · F11 · 0 | Anterior/siguiente · presentación · datos · pantalla completa · quitar zoom |

## Dónde guarda sus datos

| Archivo | Contenido |
|---|---|
| `%APPDATA%\Picatron\settings.json` | Ajustes y estado de la ventana |
| `%APPDATA%\Picatron\albums.json` | Álbumes |
| `%APPDATA%\Picatron\library.json` | Valoraciones, favoritas y etiquetas |
| `%LOCALAPPDATA%\Picatron\index.bin` | Índice de imágenes (se puede borrar: se reconstruye) |
| `%LOCALAPPDATA%\Picatron\undo\` | Copias para deshacer (se vacía al arrancar) |

## Requisitos y uso

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

```bash
dotnet run --project src/Picatron
```

Por defecto dibuja con la CPU (menos memoria); en Ajustes se puede cambiar a GPU (más fluido).

## Pruebas

Sin dependencias externas: un ejecutable de consola que genera imágenes de prueba (con mensajes ocultos,
archivos incrustados, metadatos sospechosos…) y comprueba el análisis, el giro sin pérdida, la limpieza de
metadatos, los duplicados y el orden natural.

```bash
dotnet run --project tests/Picatron.Tests
```

## Publicar

```powershell
./scripts/publish.ps1                                   # Windows x64
./scripts/publish.ps1 -Runtimes win-x64,linux-x64,osx-arm64 -Version 1.0.0
```

Genera ejecutables autocontenidos (no necesitan .NET instalado) y un ZIP por sistema en `artifacts/`.

## Estructura

```
src/Picatron/
  Controls/VirtualGallery.cs        Mosaico virtualizado con encabezados de grupo
  Controls/EntropyChart.cs          Gráfico de entropía del análisis
  Services/ImageScanner.cs          Recorrido de unidades y formatos
  Services/IndexCache.cs            Índice en disco
  Services/LibraryWatcher.cs        Vigilancia de carpetas
  Services/ThumbnailLoader.cs       Decodificación con orientación EXIF
  Services/ShellThumbnails.cs       Miniaturas de Windows (HEIC, RAW, vídeo…)
  Services/FileOperations.cs        Papelera, giro, copias redimensionadas
  Services/JpegOrientation.cs       Giro sin pérdida de JPEG
  Services/MetadataTools.cs         Conservar o limpiar metadatos sin tocar píxeles
  Services/DuplicateFinder.cs       Huella perceptual (dHash)
  Services/ImageEditor.cs           Recorte y ajustes de color
  Services/Analysis/                Analizadores de formato, EXIF, LSB, DCT y contenido incrustado
  ViewModels/MainWindowViewModel.*  Lógica de la ventana, repartida por áreas
  Views/MainWindow.axaml            Interfaz
tests/Picatron.Tests/               Pruebas
scripts/publish.ps1                 Publicación
```

## Limitaciones conocidas

- Las miniaturas de HEIC, RAW y vídeo dependen de los códecs de Windows; en macOS y Linux esos formatos no se muestran.
- El análisis DCT solo admite JPEG secuencial (no progresivo) y no detecta métodos que conservan el histograma (OutGuess).
- La interfaz está solo en español.
- No hay actualización automática ni instalador; `publish.ps1` genera ejecutables portables.
