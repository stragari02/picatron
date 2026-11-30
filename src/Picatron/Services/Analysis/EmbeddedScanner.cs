namespace Picatron.Services.Analysis;

/// <summary>
/// Busca firmas de otros tipos de archivo dentro de la imagen: ejecutables, comprimidos, documentos y scripts.
/// Las firmas fuertes (con estructura comprobada) se buscan en todo el archivo; las débiles, que aparecen por
/// azar dentro de datos comprimidos, solo después del final de la imagen.
/// </summary>
internal static class EmbeddedScanner
{
    private const int MaxHitsPerKind = 5;

    private static readonly (byte[] Sig, string Kind, bool Strong)[] Signatures =
    [
        ("Rar!\u001A\u0007"u8.ToArray(), "Archivo RAR", true),
        ([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C], "Archivo 7-Zip", true),
        ("%PDF-"u8.ToArray(), "Documento PDF", true),
        ("PK\u0005\u0006"u8.ToArray(), "Final de un archivo ZIP", true),
        ([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "Imagen PNG", false),
        ([0xFF, 0xD8, 0xFF], "Imagen JPEG", false),
        ("GIF89a"u8.ToArray(), "Imagen GIF", false),
        ([0x1F, 0x8B, 0x08], "Datos GZIP", false),
        ([0xCA, 0xFE, 0xBA, 0xBE], "Clase Java", false),
        ("BZh"u8.ToArray(), "Datos BZIP2", false),
        ("ID3"u8.ToArray(), "Audio MP3", false),
        ("OggS"u8.ToArray(), "Audio/vídeo Ogg", false),
        ("RIFF"u8.ToArray(), "Contenedor RIFF (WAV/AVI/WebP)", false),
        ([0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70], "Vídeo MP4", false),
    ];

    private static readonly (string Token, string Kind)[] TextTokens =
    [
        ("<script", "Script HTML/JavaScript"),
        ("<?php", "Código PHP"),
        ("#!/bin/", "Script de shell"),
        ("powershell", "Comando de PowerShell"),
        ("cmd.exe", "Comando de Windows"),
        ("wscript.shell", "Script de Windows (WSH)"),
        ("<html", "Documento HTML"),
        ("javascript:", "Enlace JavaScript"),
        ("-----begin", "Clave o certificado PEM"),
    ];

    public static void Scan(byte[] b, InspectionResult r)
    {
        long end = r.EndOfImage >= 0 ? r.EndOfImage : long.MaxValue;
        var counts = new Dictionary<string, int>();

        void Hit(long offset, string kind, Severity insideSeverity)
        {
            bool after = offset >= end;
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
            if (counts[kind] > MaxHitsPerKind) return;
            r.Embedded.Add(new EmbeddedHit(offset, kind, after, after ? Severity.Danger : insideSeverity));
        }

        for (long i = 0; i + 4 <= b.Length; i++)
        {
            byte c = b[i];

            // Ejecutable de Windows: "MZ" + puntero válido a la cabecera "PE\0\0"
            if (c == 'M' && b[i + 1] == 'Z' && i + 0x40 <= b.Length)
            {
                long pe = Bytes.LE32(b, i + 0x3C);
                if (pe is >= 0x40 and < 4096 && Bytes.Matches(b, i + pe, "PE\0\0"u8))
                    Hit(i, "Ejecutable de Windows (PE/EXE/DLL)", Severity.Danger);
            }
            // Ejecutable de Linux: "\x7FELF" + clase y orden de bytes válidos
            else if (c == 0x7F && b[i + 1] == 'E' && b[i + 2] == 'L' && b[i + 3] == 'F' && i + 6 <= b.Length
                     && b[i + 4] is 1 or 2 && b[i + 5] is 1 or 2)
            {
                Hit(i, "Ejecutable de Linux (ELF)", Severity.Danger);
            }
            // Entrada de un ZIP (también DOCX, JAR, APK…): "PK\3\4" + versión razonable
            else if (c == 'P' && b[i + 1] == 'K' && b[i + 2] == 3 && b[i + 3] == 4 && i + 6 <= b.Length && b[i + 4] <= 63)
            {
                Hit(i, "Archivo ZIP (o DOCX/JAR/APK)", Severity.Warning);
            }

            foreach (var (sig, kind, strong) in Signatures)
            {
                if (c != sig[0] || !Bytes.Matches(b, i, sig)) continue;
                if (!strong && i < end) continue; // las firmas débiles solo cuentan tras el final
                if (i == 0) continue;            // la propia firma del archivo
                Hit(i, kind, strong ? Severity.Warning : Severity.Info);
            }

            byte lower = (byte)(c | 0x20);
            foreach (var (token, kind) in TextTokens)
            {
                if (lower != token[0] || !MatchesIgnoreCase(b, i, token)) continue;
                Hit(i, kind, Severity.Danger);
            }
        }

        foreach (var (kind, n) in counts.Where(kv => kv.Value > MaxHitsPerKind))
            r.Embedded.Add(new EmbeddedHit(-1, $"{kind}: {n - MaxHitsPerKind} coincidencias más", false, Severity.Info));

        foreach (var group in r.Embedded.Where(h => h.Offset >= 0 && h.Severity >= Severity.Warning).GroupBy(h => h.Kind))
        {
            var first = group.First();
            var where = first.AfterEnd ? "después del final de la imagen" : "dentro de los datos de la imagen";
            r.Findings.Add(new Finding(group.Max(h => h.Severity), $"Posible contenido incrustado: {group.Key}",
                $"{group.Count()} coincidencia(s), la primera en 0x{first.Offset:X}, {where}."));
        }
    }

    private static bool MatchesIgnoreCase(byte[] b, long i, string token)
    {
        if (i + token.Length > b.Length) return false;
        for (int k = 0; k < token.Length; k++)
        {
            byte ch = b[i + k];
            if (ch is >= (byte)'A' and <= (byte)'Z') ch = (byte)(ch | 0x20);
            if (ch != token[k]) return false;
        }
        return true;
    }
}
