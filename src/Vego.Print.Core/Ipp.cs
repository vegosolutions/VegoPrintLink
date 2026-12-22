using System.Buffers.Binary;
using System.Text;

namespace Vego.Print.Core;

public sealed record IppRequest(byte Major, byte Minor, ushort Operation, int Id,
    Dictionary<string, string> Attributes, int DocumentOffset);

public static class Ipp
{
    public static IppRequest Parse(byte[] bytes)
    {
        if (bytes.Length < 9) throw new InvalidDataException("IPP incompleto.");
        ushort op = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2));
        int id = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4)), pos = 8;
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string name = "";
        while (pos < bytes.Length)
        {
            byte tag = bytes[pos++];
            if (tag == 3) return new(bytes[0], bytes[1], op, id, attrs, pos);
            if (tag <= 0x0f) { name = ""; continue; }
            if (pos + 2 > bytes.Length) break;
            int nl = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos)); pos += 2;
            if (pos + nl + 2 > bytes.Length) break;
            if (nl > 0) name = Encoding.ASCII.GetString(bytes, pos, nl);
            pos += nl;
            int vl = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos)); pos += 2;
            if (pos + vl > bytes.Length) break;
            if (name.Length > 0)
                attrs[name] = (tag is 0x21 or 0x23) && vl == 4
                    ? BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : tag == 0x22 && vl == 1 ? (bytes[pos] == 0 ? "false" : "true")
                    : Encoding.UTF8.GetString(bytes, pos, vl);
            pos += vl;
        }
        throw new InvalidDataException("Atributos IPP incompletos.");
    }

    public static byte[] Response(IppRequest request, string printer, string uri, ushort status = 0, int jobId = 0, int jobState = 9)
    {
        using var s = new MemoryStream();
        void B(byte v) => s.WriteByte(v);
        void U16(int v) { B((byte)(v >> 8)); B((byte)v); }
        void I32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); s.Write(b); }
        void Attr(byte tag, string name, byte[] value)
        {
            B(tag); var n = Encoding.ASCII.GetBytes(name); U16(n.Length); s.Write(n); U16(value.Length); s.Write(value);
        }
        void Text(byte tag, string name, string value) => Attr(tag, name, Encoding.UTF8.GetBytes(value));
        void Int(byte tag, string name, int value) { byte[] b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, value); Attr(tag, name, b); }
        void Member(string name) => Text(0x4a, "", name);
        void MediaCollection(string name)
        {
            Attr(0x34, name, Array.Empty<byte>());
            Member("media-size"); Attr(0x34, "", Array.Empty<byte>());
            Member("x-dimension"); Int(0x21, "", 21000);
            Member("y-dimension"); Int(0x21, "", 29700);
            Attr(0x37, "", Array.Empty<byte>());
            Member("media-key"); Text(0x44, "", "iso_a4_210x297mm");
            Attr(0x37, "", Array.Empty<byte>());
        }
        B(2); B(0); U16(status); I32(request.Id);
        B(1); Text(0x47, "attributes-charset", "utf-8"); Text(0x48, "attributes-natural-language", "en");
        if (status == 0 && request.Operation == 0x0b)
        {
            B(4);
            string ippUri = uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "ipp://" + uri[7..] : uri;
            Text(0x45, "printer-uri-supported", ippUri);
            Text(0x44, "uri-authentication-supported", "none"); Text(0x44, "uri-security-supported", "none");
            Text(0x42, "printer-name", printer); Text(0x41, "printer-info", printer);
            Text(0x41, "printer-make-and-model", "Vego PrintLink");
            Text(0x41, "printer-device-id", "MFG:Vego;MDL:Vego IPP;CMD:PWGRaster;");
            var uuidBytes = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(ippUri + "|" + printer));
            Text(0x45, "printer-uuid", "urn:uuid:" + new Guid(uuidBytes.AsSpan(0, 16)).ToString());
            Int(0x23, "printer-state", 3); Text(0x44, "printer-state-reasons", "none");
            Attr(0x22, "printer-is-accepting-jobs", new byte[] { 1 });
            Attr(0x22, "color-supported", new byte[] { 0 });
            Text(0x49, "document-format-default", "image/pwg-raster");
            Text(0x49, "document-format-supported", "image/pwg-raster");
            Text(0x44, "ipp-versions-supported", "2.0");
            Int(0x23, "operations-supported", 2);
            foreach (int op in new[] { 4, 5, 6, 8, 9, 11 }) Int(0x23, "", op);
            Attr(0x22, "multiple-document-jobs-supported", new byte[] { 0 });
            Text(0x44, "pwg-raster-document-type-supported", "sgray_8");
            byte[] resolution = new byte[9];
            BinaryPrimitives.WriteInt32BigEndian(resolution, 300);
            BinaryPrimitives.WriteInt32BigEndian(resolution.AsSpan(4), 300); resolution[8] = 3;
            Attr(0x32, "pwg-raster-document-resolution-supported", resolution);
            Attr(0x32, "printer-resolution-supported", resolution);
            Attr(0x32, "printer-resolution-default", resolution);
            Text(0x44, "print-color-mode-supported", "monochrome");
            Text(0x44, "print-color-mode-default", "monochrome");
            Text(0x44, "sides-supported", "one-sided"); Text(0x44, "sides-default", "one-sided");
            Text(0x44, "media-supported", "iso_a4_210x297mm"); Text(0x44, "media-default", "iso_a4_210x297mm");
            Text(0x44, "media-ready", "iso_a4_210x297mm");
            MediaCollection("media-col-default"); MediaCollection("media-col-database"); MediaCollection("media-col-ready");
            Text(0x47, "charset-configured", "utf-8"); Text(0x47, "charset-supported", "utf-8");
            Text(0x48, "natural-language-configured", "en"); Text(0x48, "generated-natural-language-supported", "en");
            Text(0x44, "compression-supported", "none");
            Int(0x21, "printer-up-time", 1); Int(0x21, "queued-job-count", 0);
            Text(0x44, "pdl-override-supported", "not-attempted");
            Attr(0x33, "copies-supported", new byte[] { 0,0,0,1,0,0,0,1 }); Int(0x21, "copies-default", 1);
        }
        if (status == 0 && jobId > 0)
        {
            B(2); Int(0x21, "job-id", jobId); Text(0x45, "job-uri", uri + "/jobs/" + jobId);
            Int(0x23, "job-state", jobState);
            Text(0x44, "job-state-reasons", jobState == 9 ? "job-completed-successfully" : jobState == 7 ? "job-canceled-by-user" : "job-data-insufficient");
        }
        B(3); return s.ToArray();
    }
}
