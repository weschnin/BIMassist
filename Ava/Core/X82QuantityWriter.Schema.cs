using System.Xml.Schema;

namespace BIMassist.Ava.Core;

public static partial class X82QuantityWriter
{
    private static readonly Lazy<XmlSchemaSet> CatalogSchema = new(() =>
        X31Writer.LoadOfficialSchema(Ns, "GAEB_DA_XML_82_3.3_2021-05.xsd", CatalogMainSchema));

    // Gzip/base64 of the byte-pinned official GAEB DA82 main XSD in tests/AvaX31Tests/Fixtures/Official.
    // Shares the exact embedded 2021-05 library with DA31 and uses no filesystem or network resolver.
    // SHA-256 6fcf94f41aeac0a060d29251ca085e29aa659b1c6b2d4872a76788cc7512c52b
    private const string CatalogMainSchema =
        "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";
}
