using System.IO.Compression;
using System.Text;

namespace Vego.Print.Core;

public static class PrintFormat
{
    public static string Identify(string path)
    {
        using var file = File.OpenRead(path);
        byte[] header = new byte[8];
        int n = file.Read(header);
        if (n >= 5 && Encoding.ASCII.GetString(header, 0, 5) == "%PDF-") return "PDF";
        if (n >= 2 && header[0] == 0x50 && header[1] == 0x4B)
        {
            try
            {
                file.Position = 0;
                using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
                foreach (var entry in zip.Entries)
                    if (entry.FullName.EndsWith(".fdseq", StringComparison.OrdinalIgnoreCase) ||
                        entry.FullName.EndsWith(".fdoc", StringComparison.OrdinalIgnoreCase) ||
                        entry.FullName.EndsWith(".fpage", StringComparison.OrdinalIgnoreCase)) return "XPS";
            }
            catch (InvalidDataException) { }
            return "ZIP/desconhecido";
        }
        return n == 0 ? "vazio" : "RAW/desconhecido";
    }

    public static bool IsVirtualDriver(string driver) =>
        driver.Contains("Print to PDF", StringComparison.OrdinalIgnoreCase) ||
        driver.Contains("XPS Document Writer", StringComparison.OrdinalIgnoreCase) ||
        driver.Contains("OneNote", StringComparison.OrdinalIgnoreCase);
}
