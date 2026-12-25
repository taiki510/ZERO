using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 追記の書き出し・取り込み（#548、リスクA。record-addenda.md 10節）の受入試験。実装前に書いた受入テスト（実装は #548 の実装の PR。Pending を外した）。
/// 場面：元A（追記つきで訂正済み）、元B（追記を取消してから元も取消）、元C（破棄した追記の下書きと、取消した追記）。
/// 取り込みの順（元の記録 → 元の版 → 追記の記録、追記の取消・破棄 → 元の取消）の往復で、追記と元の結び付き・取消の状態が戻ること（元の取消の行が追記の生きている行より先に来ると止まる設計の確かめ）。
/// 危険事象 HZ-108：取り込み先で、取消した元の下に生きた追記が出ない。HZ-101：取り込み先で、追記の患者が元と違う行は入らない。
/// </summary>
public sealed class Issue548ExportTests : TenantExportTestBase
{
    private sealed record Seeded(Setup S, string PatientId, string RecordA, string AddendumOnA, string RecordB, string AddendumOnB);

    private static string Id(JsonNode? node) => (string)node!["recordId"]!;

    private async Task<Seeded> SeedAsync()
    {
        var s = await SetUpReceptionAsync();
        // 取り込みは管理者のいない医療機関を拒む（access.no_admin）。拒む試験が別の理由で通らないよう、管理者を置く（実装の PR で足した）。
        await CreateStaffAsync(s.Tenant, "test-admin-01", "試験 管理者一", Zero.Api.Tests.Authorization.Role.Admin);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));

        async Task<(string Encounter, string Record, string Version)> FinalizedAsync(Guid? department)
        {
            var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, department, sameDayReason: department is null ? null : "架空の理由"));
            var (record, revision) = await CreateDraftOkAsync(s.Physician, encounter, patient.Id);
            revision = await SaveOkAsync(s.Physician, record, patient.Id, encounter, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
            var response = await FinalizeAsync(s.Physician, record, patient.Id, encounter, revision);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (encounter, record, (string)(await JsonOf(response))!["versionId"]!);
        }

        async Task<(string Record, string Version)> AddendumAsync(string original, string encounter, string baseVersion)
        {
            var created = await s.Physician.PostAsync($"/api/records/{original}/addenda", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(),
                ["patientId"] = patient.Id,
                ["encounterId"] = encounter,
                ["baseVersionId"] = baseVersion,
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var json = (await JsonOf(created))!;
            var recordId = (string)json["recordId"]!;
            var saved = await s.Physician.SendAsync(HttpMethod.Put, $"/api/records/{recordId}/draft", new JsonObject
            {
                ["patientId"] = patient.Id,
                ["encounterId"] = encounter,
                ["versionNumber"] = 1,
                ["attemptNumber"] = 1,
                ["expectedRevision"] = (int)json["revision"]!,
                ["subjective"] = "追記の本文",
                ["objective"] = "",
                ["assessment"] = "",
                ["plan"] = "",
            });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var finalized = await s.Physician.PostAsync($"/api/records/{recordId}/finalize", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(),
                ["patientId"] = patient.Id,
                ["encounterId"] = encounter,
                ["versionNumber"] = 1,
                ["attemptNumber"] = 1,
                ["expectedRevision"] = (int)(await JsonOf(saved))!["revision"]!,
            });
            Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
            return (recordId, (string)(await JsonOf(finalized))!["versionId"]!);
        }

        async Task VoidAsync(string record, string encounter, string version)
        {
            var response = await s.Physician.PostAsync($"/api/records/{record}/void", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(),
                ["patientId"] = patient.Id,
                ["encounterId"] = encounter,
                ["versionId"] = version,
                ["reason"] = "架空の理由",
            });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var (ea, ra, va) = await FinalizedAsync(null);
        var addendumOnA = await AddendumAsync(ra, ea, va);
        // 元A を訂正する（追記は版1を指したまま）
        var correction = await s.Physician.PostAsync($"/api/records/{ra}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patient.Id,
            ["encounterId"] = ea,
            ["baseVersionId"] = va,
        });
        Assert.Equal(HttpStatusCode.Created, correction.StatusCode);
        var corrected = (await JsonOf(correction))!;
        var accepted = (await GetEncounterAsync(s.Physician, ea))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var save = await s.Physician.SendAsync(HttpMethod.Put, $"/api/records/{ra}/draft", new JsonObject
        {
            ["patientId"] = patient.Id,
            ["encounterId"] = ea,
            ["versionNumber"] = 2,
            ["attemptNumber"] = 1,
            ["expectedRevision"] = (int)corrected["revision"]!,
            ["subjective"] = "訂正した訴え",
            ["objective"] = "架空の所見",
            ["assessment"] = "架空の評価",
            ["plan"] = "架空の計画",
            ["clinicalAt"] = accepted.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["correctionReason"] = "架空の理由：誤記",
        });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var fin = await s.Physician.PostAsync($"/api/records/{ra}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patient.Id,
            ["encounterId"] = ea,
            ["versionNumber"] = 2,
            ["attemptNumber"] = 1,
            ["expectedRevision"] = (int)(await JsonOf(save))!["revision"]!,
        });
        Assert.Equal(HttpStatusCode.OK, fin.StatusCode);

        // 元B：追記を取消してから、元も取消す
        var (eb, rb, vb) = await FinalizedAsync(s.Diabetes);
        var addendumOnB = await AddendumAsync(rb, eb, vb);
        await VoidAsync(addendumOnB.Record, eb, addendumOnB.Version);
        await VoidAsync(rb, eb, vb);
        return new Seeded(s, patient.Id, ra, addendumOnA.Record, rb, addendumOnB.Record);
    }

    [Fact]
    [Trait("Req", "REQ-322")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_addenda_with_their_originals_and_voidings_round_trip_unchanged_in_the_import_order_of_the_design()
    {
        var seeded = await SeedAsync();
        var original = await SnapshotAsync(Root.Database, seeded.S.Tenant.Id);

        var (target, folder) = await RoundTripAsync(seeded.S.Tenant);

        var records = RowsOf(folder, "records/clinical_record.ndjson");
        var addenda = records.Where(r => (string?)r["recordType"] == "physician_addendum").ToList();
        Assert.Equal(2, addenda.Count);
        Assert.All(addenda, r =>
        {
            Assert.NotNull(r["addendumOfRecordId"]);
            Assert.NotNull(r["addendumOfVersionId"]);
            Assert.Equal(1, (int)r["addendumOfVersionNumber"]!);
        });
        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, seeded.S.Tenant.Id), "取り込んだ記録の表");
        // 取り込み先でも、取消した元に生きた追記がない・追記の患者は元と同じ
        Assert.Equal(0, await CountAsync(target.Database, """
            SELECT count(*) FROM records.clinical_record a JOIN records.clinical_record o ON o.id = a.addendum_of_record_id
            WHERE a.record_type = 'physician_addendum' AND (a.patient_id <> o.patient_id
              OR (EXISTS (SELECT 1 FROM records.record_voiding v WHERE v.record_id = o.id) AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = a.id)))
            """));
    }

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_an_export_without_the_voiding_row_of_an_addendum_whose_original_is_voided_is_refused_and_nothing_is_imported()
    {
        var seeded = await SeedAsync();
        var folder = await ExportOkAsync(seeded.S.Tenant);
        var tampered = Clone(folder);
        Rewrite(tampered, "records/record_voiding.ndjson", rows => rows.Where(r => Id(r) != seeded.AddendumOnB).ToList());
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains("records.voided_original_has_live_addendum", output, StringComparison.Ordinal); // 当たった条件まで照らす（実装の PR で足した）
        Assert.Empty(await TenantsOfAsync(target.Database));
    }

    [Fact]
    [Trait("Hazard", "HZ-101")]
    public async Task HZ101_an_export_whose_addendum_names_a_patient_different_from_its_original_is_refused_and_nothing_is_imported()
    {
        var seeded = await SeedAsync();
        var folder = await ExportOkAsync(seeded.S.Tenant);
        var tampered = Clone(folder);
        Rewrite(tampered, "records/clinical_record.ndjson", rows =>
        {
            var addendum = rows.Single(r => (string)r["id"]! == seeded.AddendumOnA);
            addendum["patientId"] = Guid.NewGuid().ToString();
            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains("records.addendum_original_mismatch", output, StringComparison.Ordinal); // 当たった条件まで照らす（実装の PR で足した）
        Assert.Empty(await TenantsOfAsync(target.Database));
    }
}