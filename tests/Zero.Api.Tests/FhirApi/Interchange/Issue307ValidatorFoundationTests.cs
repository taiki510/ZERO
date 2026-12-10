using System.Text.Json.Nodes;
using Zero.Kernel.Fhir;
using Zero.Modules.FhirApi.Interchange;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の1つ目の PR（正規URLと検証の土台。docs/specs/fhir-interchange.md 13節）の開発者の試験。
/// 受入テストの T-V1・T-V3・T-V4・T-D2 は、確かめる材料を運用者の手順 <c>--export-fhir</c>（2つ目の PR）の書き出しから取るので、
/// 2つ目の PR まで通せない。ここでは、同じ対照（7.3）を、試験の中で手で組んだ架空のリソースと、製品の埋め込みの定義（4.3）に当て、
/// 製品の検証器（ProductFhirValidator）と独自の定義が1つ目の PR の時点で働くことを確かめる。受入テストの代わりではなく、受入テストは2つ目の PR で通す。
/// </summary>
[Trait("Issue", "307")]
public sealed class Issue307ValidatorFoundationTests
{
    private const string PatientId = "00000000-0000-4000-8000-000000000001";
    private const string OtherPatientId = "00000000-0000-4000-8000-000000000002";
    private const string StaffId = "00000000-0000-4000-8000-0000000000aa";

    private static string Json(JsonNode node) =>
        node.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    // ---------- 独自の定義（4.3。T-D2 と同じ確かめを、書き出しでなく埋め込みの定義に当てる） ----------

    [Fact]
    [Trait("Req", "T-D2")]
    public void Own_definitions_are_exactly_two_with_substituted_urls_notice_and_no_placeholders()
    {
        var definitions = OwnDefinitions.LoadJson();
        Assert.Equal(["CodeSystem-demographics-change-kind.json", "StructureDefinition-identity-link-suspicion.json"], definitions.Select(d => d.FileName));
        var byType = definitions.Select(d => JsonNode.Parse(d.Json)!).ToDictionary(n => (string)n["resourceType"]!, StringComparer.Ordinal);

        Assert.Equal(ZeroFhirNamespaces.DemographicsChangeKind, (string?)byType["CodeSystem"]["url"]);
        Assert.Equal(ZeroFhirCanonical.CodeSystem("demographics-change-kind"), (string?)byType["CodeSystem"]["url"]);
        Assert.Equal(["registration", "contact_update", "identity_correction"], byType["CodeSystem"]["concept"]!.AsArray().Select(c => (string?)c!["code"]));
        Assert.Equal("complete", (string?)byType["CodeSystem"]["content"]);
        Assert.True((bool?)byType["CodeSystem"]["caseSensitive"]);
        Assert.Equal("draft", (string?)byType["CodeSystem"]["status"]);

        var extension = byType["StructureDefinition"];
        Assert.Equal(ZeroFhirNamespaces.IdentityLinkSuspicion, (string?)extension["url"]);
        Assert.Equal(ZeroFhirCanonical.StructureDefinition("identity-link-suspicion"), (string?)extension["url"]);
        var elements = extension["differential"]!["element"]!.AsArray();
        Assert.Equal(ZeroFhirNamespaces.IdentityLinkSuspicion, (string?)elements.Single(e => (string?)e!["id"] == "Extension.url")!["fixedUri"]);
        Assert.Equal("closed", (string?)elements.Single(e => (string?)e!["id"] == "Extension.extension")!["slicing"]!["rules"]);
        var required = elements.Where(e => (string?)e!["sliceName"] is not null && (int?)e!["min"] == 1).Select(e => (string)e!["sliceName"]!).Order(StringComparer.Ordinal);
        Assert.Equal(["created", "createdBy", "generation", "linkId", "other", "reason"], required);
        Assert.Single(elements[0]!["constraint"]!.AsArray(), c => (string?)c!["key"] == "zero-ils-1" && (string?)c!["severity"] == "error");

        foreach (var (fileName, json) in definitions)
        {
            Assert.DoesNotContain(OwnDefinitions.CanonicalBasePlaceholder, json, StringComparison.Ordinal);
            Assert.DoesNotContain(OwnDefinitions.ReceiverNoticePlaceholder, json, StringComparison.Ordinal);
            var description = (string?)JsonNode.Parse(json)!["description"] ?? "";
            Assert.True(description.Contains(OwnDefinitions.ReceiverNotice, StringComparison.Ordinal), $"{fileName} の説明に受け手への注意の文がない");
            foreach (var word in new[] { "versionId", "current", "entered-in-error" })
                Assert.Contains(word, description, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "T-D2")]
    public void Own_definitions_validate_without_errors_or_warnings_in_the_product_validator()
    {
        foreach (var (fileName, json) in OwnDefinitions.LoadJson())
        {
            var outcome = ProductFhirValidator.Validate(json);
            Assert.True(outcome.Errors.Count == 0 && outcome.Warnings.Count == 0, $"{fileName}：{outcome}");
        }
    }

    // ---------- T-V1 と同じ対照：拡張の定義を読み込んでいる ----------

    private static JsonObject Suspicion(bool removed = false, string? dropPart = null)
    {
        var parts = new JsonArray
        {
            new JsonObject { ["url"] = "linkId", ["valueId"] = "00000000-0000-4000-8000-0000000000c1" },
            new JsonObject { ["url"] = "other", ["valueReference"] = new JsonObject { ["reference"] = $"Patient/{OtherPatientId}" } },
            new JsonObject { ["url"] = "generation", ["valuePositiveInt"] = 1 },
            new JsonObject { ["url"] = "reason", ["valueString"] = "架空の理由：氏名と生年月日が同じ" },
            new JsonObject { ["url"] = "created", ["valueDateTime"] = "2026-12-01T09:00:00.123456+09:00" },
            new JsonObject { ["url"] = "createdBy", ["valueReference"] = new JsonObject { ["reference"] = $"Practitioner/{StaffId}" } },
        };
        if (removed)
        {
            parts.Add(new JsonObject { ["url"] = "removed", ["valueDateTime"] = "2026-12-02T09:00:00+09:00" });
            parts.Add(new JsonObject { ["url"] = "removalReason", ["valueString"] = "架空の理由：別人と確かめた" });
            parts.Add(new JsonObject { ["url"] = "removedBy", ["valueReference"] = new JsonObject { ["reference"] = $"Practitioner/{StaffId}" } });
        }

        if (dropPart is not null) parts.Remove(parts.First(p => (string?)p!["url"] == dropPart));
        return new JsonObject { ["url"] = ZeroFhirNamespaces.IdentityLinkSuspicion, ["extension"] = parts };
    }

    private static JsonObject PatientWith(params JsonObject[] extensions) => new()
    {
        ["resourceType"] = "Patient",
        ["id"] = PatientId,
        ["extension"] = new JsonArray(extensions.Select(e => (JsonNode)e).ToArray()),
        ["identifier"] = new JsonArray(new JsonObject { ["system"] = ZeroFhirNamespaces.PatientNumber, ["value"] = "00000018" }),
        ["name"] = new JsonArray(new JsonObject { ["text"] = "架空　太郎" }),
        ["gender"] = "male",
        ["birthDate"] = "1980-04-02",
    };

    [Fact]
    [Trait("Req", "T-V1")]
    public void Product_validator_resolves_own_definitions_and_catches_extension_errors_that_the_validator_without_them_misses()
    {
        Assert.True(ProductFhirValidator.CanResolve(ZeroFhirNamespaces.IdentityLinkSuspicion));
        Assert.True(ProductFhirValidator.CanResolve(ZeroFhirNamespaces.DemographicsChangeKind));
        Assert.False(ProductFhirValidator.CanResolve(ZeroFhirNamespaces.IdentityLinkSuspicion, loadOwnDefinitions: false)); // 対照
        Assert.False(ProductFhirValidator.CanResolve(ZeroFhirNamespaces.DemographicsChangeKind, loadOwnDefinitions: false));

        foreach (var good in new[] { PatientWith(Suspicion()), PatientWith(Suspicion(removed: true)) })
        {
            var outcome = ProductFhirValidator.Validate(Json(good));
            Assert.True(outcome.Errors.Count == 0 && outcome.Warnings.Count == 0, $"細工しない Patient が通らない：{outcome}");
        }

        var unknownPart = Suspicion();
        unknownPart["extension"]!.AsArray().Add(new JsonObject { ["url"] = "bogus", ["valueString"] = "架空" });
        var broken = new (string Label, JsonObject Patient)[]
        {
            ("必須の部分（reason）を除く", PatientWith(Suspicion(dropPart: "reason"))),
            ("定義にない部分を足す", PatientWith(unknownPart)),
            ("外した記録の3つのうち removedBy だけがない（不変条件 zero-ils-1）", PatientWith(Suspicion(removed: true, dropPart: "removedBy"))),
        };
        foreach (var (label, patient) in broken)
        {
            var product = ProductFhirValidator.Validate(Json(patient));
            Assert.True(product.Errors.Count > 0, $"{label}：製品の検証器が拡張の誤りを見逃した：{product}");
            var withoutDefinitions = ProductFhirValidator.Validate(Json(patient), loadOwnDefinitions: false);
            Assert.True(withoutDefinitions.Errors.Count == 0, $"{label}：対照（定義なし）が誤りを出した＝定義の読み込みを確かめていない：{withoutDefinitions}");
        }
    }

    // ---------- T-V3・T-V4 と同じ対照：用語集を読み込めている、「誤り0件」に頼らない ----------

    private static JsonObject DocumentReference(string contentType) => new()
    {
        ["resourceType"] = "DocumentReference",
        ["id"] = "00000000-0000-4000-8000-0000000000d1",
        ["status"] = "current",
        ["subject"] = new JsonObject { ["reference"] = $"Patient/{PatientId}" },
        ["content"] = new JsonArray(new JsonObject
        {
            ["attachment"] = new JsonObject { ["contentType"] = contentType, ["title"] = "S", ["data"] = Convert.ToBase64String("架空の所見"u8.ToArray()) },
        }),
    };

    [Fact]
    [Trait("Req", "T-V3")]
    public void Product_validator_loads_the_terminology_so_content_type_outside_the_list_is_an_error()
    {
        Assert.True(ProductFhirValidator.CanResolve("urn:ietf:bcp:13"));
        Assert.Empty(ProductFhirValidator.Validate(Json(DocumentReference("text/plain;charset=UTF-8"))).Errors);

        var lower = Json(DocumentReference("text/plain;charset=utf-8"));
        var product = ProductFhirValidator.Validate(lower);
        Assert.True(product.Errors.Count > 0, $"一覧にない contentType が誤りにならない：{product}");
        var withoutTerminology = ProductFhirValidator.Validate(lower, loadTerminology: false);
        Assert.True(withoutTerminology.Errors.Count == 0, $"対照（用語集なし）でも誤りになる＝用語集の読み込みを確かめていない：{withoutTerminology}");
    }

    [Fact]
    [Trait("Req", "T-V4")]
    public void Product_validator_passes_content_type_json_so_its_zero_errors_cannot_be_the_guard()
    {
        // E1 の観察：json は用語集の一覧にあるので通る。検証器の「誤り0件」は正しさを意味しない（読み直しで拒むのは2つ目の PR の T-V4）。
        var outcome = ProductFhirValidator.Validate(Json(DocumentReference("json")));
        Assert.True(outcome.Errors.Count == 0, $"E1 の観察と違う：{outcome}");
    }

    [Fact]
    [Trait("Req", "T-V1")]
    public void Validator_reports_json_that_the_strict_reader_cannot_read_as_an_error()
    {
        var outcome = ProductFhirValidator.Validate("""{"resourceType":"Patient","unknownElement":1}""");
        Assert.NotEmpty(outcome.Errors);
    }
}
