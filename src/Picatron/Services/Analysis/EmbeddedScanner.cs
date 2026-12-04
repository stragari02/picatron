namespace Picatron.Services.Analysis;

/// <summary>
/// Looks for signatures of other file types inside the image: executables, archives, documents and scripts.
/// Strong signatures (with verified structure) are searched across the whole file; weak ones, which appear by
/// chance inside compressed data, only after the end of the image.
/// </summary>
internal static class EmbeddedScanner
{
    private const int MaxHitsPerKind = 5;

    private static readonly (byte[] Sig, string Kind, bool Strong)[] Signatures =
    [
        ("Rar!\u001A\u0007"u8.ToArray(), L.T("RAR archive"), true),
        ([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C], L.T("7-Zip archive"), true),
        ("%PDF-"u8.ToArray(), L.T("PDF document"), true),
        ("PK\u0005\u0006"u8.ToArray(), L.T("End of a ZIP file"), true),
        ([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], L.T("PNG image"), false),
        ([0xFF, 0xD8, 0xFF], L.T("JPEG image"), false),
        ("GIF89a"u8.ToArray(), L.T("GIF image"), false),
        ([0x1F, 0x8B, 0x08], L.T("GZIP data"), false),
        ([0xCA, 0xFE, 0xBA, 0xBE], L.T("Java class"), false),
        ("BZh"u8.ToArray(), L.T("BZIP2 data"), false),
        ("ID3"u8.ToArray(), "Audio MP3", false),
        ("OggS"u8.ToArray(), L.T("Ogg audio/video"), false),
        ("RIFF"u8.ToArray(), L.T("RIFF container (WAV/AVI/WebP)"), false),
        ([0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70], L.T("MP4 video"), false),
    ];

    private static readonly (string Token, string Kind)[] TextTokens =
    [
        ("<script", "Script HTML/JavaScript"),
        ("<?php", L.T("PHP code")),
        ("#!/bin/", L.T("Shell script")),
        ("powershell", L.T("PowerShell command")),
        ("cmd.exe", L.T("Windows command")),
        ("wscript.shell", L.T("Windows script (WSH)")),
        ("<html", L.T("HTML document")),
        ("javascript:", L.T("JavaScript link")),
        ("-----begin", L.T("PEM key or certificate")),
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

            // Windows executable: "MZ" + valid pointer to the "PE\0\0" header
            if (c == 'M' && b[i + 1] == 'Z' && i + 0x40 <= b.Length)
            {
                long pe = Bytes.LE32(b, i + 0x3C);
                if (pe is >= 0x40 and < 4096 && Bytes.Matches(b, i + pe, "PE\0\0"u8))
                    Hit(i, L.T("Windows executable (PE/EXE/DLL)"), Severity.Danger);
            }
            // Linux executable: "\x7FELF" + valid class and byte order
            else if (c == 0x7F && b[i + 1] == 'E' && b[i + 2] == 'L' && b[i + 3] == 'F' && i + 6 <= b.Length
                     && b[i + 4] is 1 or 2 && b[i + 5] is 1 or 2)
            {
                Hit(i, L.T("Linux executable (ELF)"), Severity.Danger);
            }
            // ZIP entry (also DOCX, JAR, APK…): "PK\3\4" + reasonable version
            else if (c == 'P' && b[i + 1] == 'K' && b[i + 2] == 3 && b[i + 3] == 4 && i + 6 <= b.Length && b[i + 4] <= 63)
            {
                Hit(i, L.T("ZIP archive (or DOCX/JAR/APK)"), Severity.Warning);
            }

            foreach (var (sig, kind, strong) in Signatures)
            {
                if (c != sig[0] || !Bytes.Matches(b, i, sig)) continue;
                if (!strong && i < end) continue; // weak signatures only count after the end
                if (i == 0) continue;            // the file's own signature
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
            r.Embedded.Add(new EmbeddedHit(-1, L.F($"{kind}: {n - MaxHitsPerKind} more matches"), false, Severity.Info));

        foreach (var group in r.Embedded.Where(h => h.Offset >= 0 && h.Severity >= Severity.Warning).GroupBy(h => h.Kind))
        {
            var first = group.First();
            var where = first.AfterEnd ? L.T("after the end of the image") : L.T("inside the image data");
            r.Findings.Add(new Finding(group.Max(h => h.Severity), L.F($"Possible embedded content: {group.Key}"),
                L.F($"{group.Count()} match(es), the first at 0x{first.Offset:X}, {where}.")));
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
