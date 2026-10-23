using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Domain.Tests;
public sealed class CompanyLogoImageTests
{
    private const string Logo="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR4nGP4DwQACfsD/fteaysAAAAASUVORK5CYII=";
    [Fact] public void Canonical_logo_validates_but_remote_references_are_never_resolved()
    {Assert.Equal(Logo,CompanyLogoImage.Validate(Logo));Assert.Null(CompanyLogoImage.Embedded("https://example.com/logo.png"));}
    [Fact] public void Truncation_crc_corruption_excess_dimensions_and_oversize_fail()
    {
        var bytes=Convert.FromBase64String(Logo[CompanyLogoImage.Prefix.Length..]);bytes[^1]^=1;
        Assert.Throws<ArgumentException>(()=>CompanyLogoImage.Validate(CompanyLogoImage.Prefix+Convert.ToBase64String(bytes)));
        Assert.Throws<ArgumentException>(()=>CompanyLogoImage.Validate(Logo[..^8]));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16,4),2049);
        Assert.Throws<ArgumentException>(()=>CompanyLogoImage.Validate(CompanyLogoImage.Prefix+Convert.ToBase64String(bytes)));
        Assert.Throws<ArgumentException>(()=>CompanyLogoImage.Validate(CompanyLogoImage.Prefix+new string('A',350000)));
    }
}
