using System.Buffers.Binary;
using System.Security.Cryptography;
namespace VirtualCompany.Domain.Entities;

// Portable PNG validation shared by company onboarding and local video input freezing.
public static class CompanyLogoImage
{
    public const int MaxBytes = 256 * 1024;
    public const string Prefix = "data:image/png;base64,";
    public static string? Embedded(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        return Validate(value);
    }
    public static string Validate(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal) || value.Length > Prefix.Length + ((MaxBytes + 2) / 3) * 4)
            throw new ArgumentException("Choose a PNG logo up to 256 KiB.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value[Prefix.Length..]); }
        catch (FormatException) { throw new ArgumentException("Choose a valid PNG logo."); }
        if (bytes.Length is < 45 or > MaxBytes || !bytes.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
            throw new ArgumentException("Choose a valid PNG logo up to 256 KiB.");
        var width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
        if (width is < 1 or > 2048 || height is < 1 or > 2048)
            throw new ArgumentException("Logo dimensions must be between 1 and 2048 pixels per side.");
        var offset=8; var header=false; var data=false; var end=false;
        while (offset <= bytes.Length-12)
        {
            var length=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset,4));
            if (length > (uint)(bytes.Length-offset-12)) throw new ArgumentException("PNG logo is incomplete.");
            var size=(int)length; var type=System.Text.Encoding.ASCII.GetString(bytes,offset+4,4);
            if (offset==8 && (type!="IHDR" || size!=13)) throw new ArgumentException("PNG logo header is invalid.");
            if (type=="IHDR") { if(header || offset!=8) throw new ArgumentException("PNG logo header is invalid."); header=true; }
            if (type=="acTL") throw new ArgumentException("Choose a static PNG logo.");
            uint crc=uint.MaxValue;
            foreach(var b in bytes.AsSpan(offset+4,size+4)) { crc^=b; for(var bit=0;bit<8;bit++) crc=(crc&1)!=0 ? (crc>>1)^0xedb88320u : crc>>1; }
            if (~crc!=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset+8+size,4))) throw new ArgumentException("PNG logo checksum is invalid.");
            if(type=="IDAT") data=true;
            offset+=size+12;
            if(type=="IEND") { if(size!=0 || offset!=bytes.Length) throw new ArgumentException("PNG logo ending is invalid."); end=true; break; }
        }
        if (!header || !data || !end) throw new ArgumentException("PNG logo is incomplete.");
        return Prefix+Convert.ToBase64String(bytes);
    }
    public static string Checksum(string? value) => value is null ? "" : Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
