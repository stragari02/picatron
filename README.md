# Picatron

Visor de imágenes multiplataforma (Windows, macOS, Linux) inspirado en Picasa.
Hecho en **.NET 8** con **Avalonia UI**.

![Galería](docs/galeria.png)

## Qué hace (versión inicial)

- Busca imágenes en la carpeta **Imágenes** del usuario (y sus subcarpetas) sin bloquear la interfaz.
- Galería tipo **Pinterest** (mosaico por columnas) con esquinas redondeadas, sombra suave y efecto al pasar el ratón.
- Miniaturas decodificadas en segundo plano a 400 px de ancho, con carga en paralelo limitada.
- Deslizador para cambiar el tamaño de las columnas.
- Clic en una imagen abre el **visor ampliado**:
  - `←` / `→` o los botones laterales para navegar, `Esc` o clic fuera para cerrar.
  - Rueda del ratón para hacer zoom, `0` para restablecer.
  - **Mostrar en carpeta** abre el explorador de archivos con la imagen seleccionada.
- **Abrir en explorador** abre la carpeta Imágenes en el explorador del sistema.

Formatos: JPG, PNG, GIF, BMP, WEBP, ICO.

## Requisitos

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Ejecutar

```bash
dotnet run --project src/Picatron
```

## Publicar un ejecutable

```bash
# Windows
dotnet publish src/Picatron -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
# Linux
dotnet publish src/Picatron -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
# macOS (Apple Silicon)
dotnet publish src/Picatron -c Release -r osx-arm64 --self-contained
```

## Estructura

```
src/Picatron/
  Controls/MasonryPanel.cs        Panel de mosaico por columnas
  Services/ImageScanner.cs        Búsqueda de imágenes en disco
  Services/ThumbnailLoader.cs     Miniaturas en segundo plano
  Services/SystemExplorer.cs      Abrir el explorador del sistema
  ViewModels/                     Lógica de la galería y el visor (MVVM)
  Views/MainWindow.axaml          Interfaz
```

## Próximos pasos

- Indexar imágenes de todo el sistema (con caché en disco) y vigilar cambios.
- Agrupar por carpeta, fecha, tamaño, etc.
- Álbumes.
- Panel de árbol de directorios con arrastrar y soltar para mover imágenes.
- Virtualización de la galería para bibliotecas muy grandes.
