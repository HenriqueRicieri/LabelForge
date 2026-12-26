using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Starters;

namespace LabelForge.Tests;

public sealed class LabelSchemaTests
{
    [Fact]
    public void Schema_AcceptsBothProjectVersions()
    {
        JsonObject version = Assert.IsType<JsonObject>(LabelSchema.Build()["properties"]?["SchemaVersion"]);
        Assert.False(version.ContainsKey("const"));
        Assert.Equal(1, version["minimum"]?.GetValue<int>());
        Assert.Equal(2, version["maximum"]?.GetValue<int>());
    }

    [Fact]
    public void Schema_CoversEveryJsonDerivedTypeRegisteredOnElement()
    {
        JsonObject schema = LabelSchema.Build();
        JsonObject defs = Assert.IsType<JsonObject>(schema["$defs"]);
        JsonObject elementDef = Assert.IsType<JsonObject>(defs["Element"]);
        JsonArray oneOf = Assert.IsType<JsonArray>(elementDef["oneOf"]);

        JsonDerivedTypeAttribute[] derived = typeof(Element)
            .GetCustomAttributes<JsonDerivedTypeAttribute>(inherit: false)
            .ToArray();
        Assert.NotEmpty(derived);

        foreach (JsonDerivedTypeAttribute attr in derived)
        {
            string discriminator = Assert.IsType<string>(attr.TypeDiscriminator);
            string defName = attr.DerivedType.Name;

            Assert.True(defs.ContainsKey(defName), $"LabelSchema is missing $defs entry for {defName}.");
            JsonObject typeSchema = Assert.IsType<JsonObject>(defs[defName]);
            JsonObject props = Assert.IsType<JsonObject>(typeSchema["properties"]);
            Assert.Equal(discriminator, props["$type"]?["const"]?.GetValue<string>());

            string expectedRef = $"#/$defs/{defName}";
            Assert.Contains(oneOf, n => n?["$ref"]?.GetValue<string>() == expectedRef);
        }

        Assert.Equal(derived.Length, oneOf.Count);
    }

    [Fact]
    public void Schema_ValidatesEveryStarterAt8_12_And_24_Dpmm()
    {
        int[] densities = [8, 12, 24];
        foreach (StarterLabel starter in StarterCatalog.All)
        {
            foreach (int dpmm in densities)
            {
                LabelDocument doc = starter.Create(dpmm);
                string json = LabelDocumentJson.Serialize(doc);
                IReadOnlyList<string> errors = LabelSchema.ValidateDocumentJson(json);
                Assert.True(
                    errors.Count == 0,
                    $"Starter '{starter.Name}' at {dpmm} dpmm failed schema validation: {string.Join("; ", errors)}");
            }
        }
    }

    [Fact]
    public void Schema_RejectsUnknownDiscriminatorAndInvalidDimensions()
    {
        string badJson = """
            {
              "SchemaVersion": 1,
              "Document": {
                "WidthMm": 0,
                "HeightMm": 50,
                "Dpmm": 8,
                "Elements": [ { "$type": "not_a_real_element", "X": 10, "Y": 10 } ]
              }
            }
            """;

        IReadOnlyList<string> errors = LabelSchema.ValidateDocumentJson(badJson);
        Assert.Contains(errors, e => e.Contains("WidthMm", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("not_a_real_element", StringComparison.Ordinal));
    }
}
