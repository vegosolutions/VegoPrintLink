using System.Buffers.Binary;
using System.Text;

namespace Vego.Print.Core;

public sealed record RasterPage(int Width, int Height, int DpiX, int DpiY, byte[] Gray);

public sealed class PwgRaster
{
    private readonly Stream stream;
    private bool started;
    private int pages;
    public PwgRaster(Stream stream) => this.stream = stream;

    private int Byte() => stream.ReadByte() is int b && b >= 0 ? b : throw new EndOfStreamException();

    public RasterPage? ReadPage()
    {
        if (!started)
        {
            byte[] magic = new byte[4]; stream.ReadExactly(magic);
            if (Encoding.ASCII.GetString(magic) != "RaS2") throw new InvalidDataException("Raster PWG inválido.");
            started = true;
        }
        int first = stream.ReadByte();
        if (first < 0) return null;
        if (++pages > 100) throw new InvalidDataException("Limite de páginas excedido.");
        byte[] h = new byte[1796]; h[0] = (byte)first; stream.ReadExactly(h.AsSpan(1));
        int U(int offset) => checked((int)BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(offset)));
        int w = U(372), height = U(376), bits = U(384), pixel = U(388), stride = U(392), order = U(396), color = U(400);
        int dx = U(276), dy = U(280);
        if (w <= 0 || height <= 0 || (long)w * height > 25_000_000 || dx is < 72 or > 1200 ||
            dy is < 72 or > 1200 || bits != 8 || pixel != 8 || stride != w || order != 0 ||
            color is not (0 or 3 or 18)) throw new InvalidDataException("Somente raster PWG cinza de 8 bits é aceito.");
        byte[] image = new byte[w * height], row = new byte[w];
        for (int y = 0; y < height;)
        {
            int repeats = Byte() + 1;
            if (repeats > height - y) throw new InvalidDataException("Repetição inválida.");
            int x = 0;
            while (x < w)
            {
                int code = Byte(), count = code < 128 ? code + 1 : 257 - code;
                if (code == 128 || count > w - x) throw new InvalidDataException("Linha raster inválida.");
                if (code < 128) { byte value = (byte)Byte(); row.AsSpan(x, count).Fill(value); }
                else stream.ReadExactly(row.AsSpan(x, count));
                x += count;
            }
            if (color == 3) for (int i = 0; i < w; i++) row[i] = (byte)(255 - row[i]);
            for (int i = 0; i < repeats; i++) row.CopyTo(image, (y++) * w);
        }
        return new(w, height, dx, dy, image);
    }
}
