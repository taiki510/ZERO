using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients.Insurance;

/// <summary>DB の文字（kind・change_kind・status・method・insured_relationship 列）と公開の型の対応。ここだけで決める。</summary>
internal static class InsuranceCodes
{
    public const string Medical = "medical";
    public const string PublicExpense = "public_expense";

    public const string Created = "created";
    public const string Updated = "updated";
    public const string Retracted = "retracted";

    public const string Active = "active";

    public static string Kind(InsuranceKind kind) => kind == InsuranceKind.Medical ? Medical : PublicExpense;

    public static InsuranceKind Kind(string code) => code switch
    {
        Medical => InsuranceKind.Medical,
        PublicExpense => InsuranceKind.PublicExpense,
        _ => throw new InvalidOperationException("知らない保険の種類です。"),
    };

    public static string? KindFromApi(string? text) => text is Medical or PublicExpense ? text : null;

    public static readonly string[] Methods = ["online_qualification", "qualification_certificate", "insurance_card", "recipient_certificate", "other"];

    public static string Method(InsuranceVerificationMethod method) => method switch
    {
        InsuranceVerificationMethod.OnlineQualification => "online_qualification",
        InsuranceVerificationMethod.QualificationCertificate => "qualification_certificate",
        InsuranceVerificationMethod.InsuranceCard => "insurance_card",
        InsuranceVerificationMethod.RecipientCertificate => "recipient_certificate",
        InsuranceVerificationMethod.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null),
    };

    public static InsuranceVerificationMethod Method(string code) => code switch
    {
        "online_qualification" => InsuranceVerificationMethod.OnlineQualification,
        "qualification_certificate" => InsuranceVerificationMethod.QualificationCertificate,
        "insurance_card" => InsuranceVerificationMethod.InsuranceCard,
        "recipient_certificate" => InsuranceVerificationMethod.RecipientCertificate,
        "other" => InsuranceVerificationMethod.Other,
        _ => throw new InvalidOperationException("知らない確かめの方法です。"),
    };

    public static InsuredRelationship? Relationship(string? code) => code switch
    {
        null => null,
        "insured" => InsuredRelationship.Insured,
        "dependent" => InsuredRelationship.Dependent,
        _ => throw new InvalidOperationException("知らない本人・家族の別です。"),
    };
}

/// <summary>件の同一性（1件1行、変えない。4.1節）。種類は件ごとにここだけに持つ。</summary>
internal sealed class InsuranceRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public required string Kind { get; set; }

    /// <summary>作成の二重送信の識別子（5.2節）。</summary>
    public Guid RequestId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public StaffId CreatedBy { get; set; }
}

/// <summary>件の版（追記だけ。4.2節）。取り消しの版も前の版の内容を写して持つ。</summary>
internal sealed class InsuranceVersionRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public Guid InsuranceId { get; set; }

    public required string Kind { get; set; }

    public int Version { get; set; }

    public required string ChangeKind { get; set; }

    public required string Status { get; set; }

    public int? PrevVersion { get; set; }

    public string? PrevStatus { get; set; }

    public string? InsurerNumber { get; set; }

    public string? InsuredSymbol { get; set; }

    public string? InsuredNumber { get; set; }

    public string? InsuredBranch { get; set; }

    public string? InsuredRelationship { get; set; }

    public string? PayerNumber { get; set; }

    public string? RecipientNumber { get; set; }

    public DateOnly? ValidFrom { get; set; }

    public DateOnly? ValidTo { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }

    /// <summary>内容（番号・期間）が同じか。NULL どうしは同じ、NULL と値は違う。理由・状態・版は比べない。</summary>
    public bool SameContent(InsuranceVersionRow other) =>
        InsurerNumber == other.InsurerNumber && InsuredSymbol == other.InsuredSymbol && InsuredNumber == other.InsuredNumber
        && InsuredBranch == other.InsuredBranch && InsuredRelationship == other.InsuredRelationship && PayerNumber == other.PayerNumber
        && RecipientNumber == other.RecipientNumber && ValidFrom == other.ValidFrom && ValidTo == other.ValidTo;

    /// <summary>二重の記録の確かめで比べる番号が同じか（主保険は保険者番号・記号・番号・枝番、公費は公費負担者番号・受給者番号）。</summary>
    public bool SameNumbers(InsuranceVersionRow other) =>
        Kind == other.Kind && InsurerNumber == other.InsurerNumber && InsuredSymbol == other.InsuredSymbol && InsuredNumber == other.InsuredNumber
        && InsuredBranch == other.InsuredBranch && PayerNumber == other.PayerNumber && RecipientNumber == other.RecipientNumber;

    /// <summary>変わった項目の名前（API の名前。前の版と比べる）。</summary>
    public List<string> ChangedFrom(InsuranceVersionRow before)
    {
        var changed = new List<string>();
        void Add(string name, bool same)
        {
            if (!same)
            {
                changed.Add(name);
            }
        }

        Add("insurerNumber", InsurerNumber == before.InsurerNumber);
        Add("insuredSymbol", InsuredSymbol == before.InsuredSymbol);
        Add("insuredNumber", InsuredNumber == before.InsuredNumber);
        Add("insuredBranch", InsuredBranch == before.InsuredBranch);
        Add("insuredRelationship", InsuredRelationship == before.InsuredRelationship);
        Add("payerNumber", PayerNumber == before.PayerNumber);
        Add("recipientNumber", RecipientNumber == before.RecipientNumber);
        Add("validFrom", ValidFrom == before.ValidFrom);
        Add("validTo", ValidTo == before.ValidTo);
        return changed;
    }

    public InsuranceVersionRow CopyContent() => new()
    {
        Kind = Kind, ChangeKind = ChangeKind, Status = Status,
        InsurerNumber = InsurerNumber, InsuredSymbol = InsuredSymbol, InsuredNumber = InsuredNumber, InsuredBranch = InsuredBranch,
        InsuredRelationship = InsuredRelationship, PayerNumber = PayerNumber, RecipientNumber = RecipientNumber, ValidFrom = ValidFrom, ValidTo = ValidTo,
    };

    public PatientInsuranceVersion ToPublic() => new(
        InsuranceVersionId.From(Id), Patients.InsuranceId.From(InsuranceId), PatientId, InsuranceCodes.Kind(Kind), Version, ChangeKind, Status == InsuranceCodes.Retracted,
        InsurerNumber is null ? null : new InsurerNumber(InsurerNumber), InsuredSymbol, InsuredNumber, InsuredBranch, InsuranceCodes.Relationship(InsuredRelationship),
        PayerNumber is null ? null : new PublicExpensePayerNumber(PayerNumber), RecipientNumber is null ? null : new PublicExpenseRecipientNumber(RecipientNumber),
        new InsuranceValidityPeriod(ValidFrom, ValidTo), RecordedAt, RecordedBy);
}

/// <summary>確かめた日と方法（追記だけ。4.3節）。訂正・取り消しを持たない。</summary>
internal sealed class InsuranceVerificationRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public Guid InsuranceId { get; set; }

    public DateOnly VerifiedOn { get; set; }

    public required string Method { get; set; }

    public Guid RequestId { get; set; }

    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }
}

/// <summary>保険の訂正・取り消しの後の確かめ終わり（追記だけ。4.4節）。</summary>
internal sealed class InsuranceReviewAcknowledgementRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public Guid InsuranceVersionId { get; set; }

    public required string ChangeKind { get; set; }

    public DateTimeOffset AcknowledgedAt { get; set; }

    public StaffId AcknowledgedBy { get; set; }
}

/// <summary>
/// 4つの表の EF のモデル（4節）。CHECK・一意・外部キーはここに書き、移行に出る。行単位のセキュリティと zero_app の権限（SELECT・INSERT だけ）は
/// 移行の SQL で足す（EF のモデルには出ない）。
/// </summary>
internal static class InsuranceModel
{
    /// <summary>移行で足す表（DatabasePrivilegeRules・DatabasePrivilegeManifest と同じ一覧）。</summary>
    public static readonly string[] Tables = ["insurance", "insurance_version", "insurance_verification", "insurance_review_acknowledgement"];

    private static string Text(string column, int max) => $"{column} IS NULL OR (char_length(btrim({column})) >= 1 AND char_length({column}) <= {max})";

    public static void Build(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InsuranceRow>(entity =>
        {
            entity.ToTable("insurance", t => t.HasCheckConstraint("ck_insurance_kind", "kind IN ('medical','public_expense')"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.RequestId });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId, x.Kind });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId });
            entity.HasIndex(x => new { x.TenantId, x.PatientId });
            entity.HasOne<PatientRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.PatientId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InsuranceVersionRow>(entity =>
        {
            entity.ToTable("insurance_version", t =>
            {
                t.HasCheckConstraint("ck_insurance_version_kind", "kind IN ('medical','public_expense')");
                t.HasCheckConstraint("ck_insurance_version_version", "version >= 1");
                t.HasCheckConstraint("ck_insurance_version_change_kind", "change_kind IN ('created','updated','retracted')");
                t.HasCheckConstraint("ck_insurance_version_status", "status IN ('active','retracted')");
                t.HasCheckConstraint("ck_insurance_version_first", "(version = 1) = (prev_version IS NULL)");
                t.HasCheckConstraint("ck_insurance_version_prev_status", "(prev_version IS NULL) = (prev_status IS NULL)");
                t.HasCheckConstraint("ck_insurance_version_prev_next", "prev_version IS NULL OR prev_version = version - 1");
                // coalesce は、前の状態が NULL のときに IN が NULL になって CHECK を素通りするのを防ぐ（4.2節の注）。
                t.HasCheckConstraint("ck_insurance_version_transition", "(change_kind, status, coalesce(prev_status, 'none')) IN (('created','active','none'), ('updated','active','active'), ('retracted','retracted','active'))");
                t.HasCheckConstraint("ck_insurance_version_insurer_number", "insurer_number IS NULL OR insurer_number ~ '^([0-9]{6}|[0-9]{8})$'");
                t.HasCheckConstraint("ck_insurance_version_insured_symbol", Text("insured_symbol", 40));
                t.HasCheckConstraint("ck_insurance_version_insured_number", Text("insured_number", 40));
                t.HasCheckConstraint("ck_insurance_version_insured_branch", "insured_branch IS NULL OR insured_branch ~ '^[0-9]{2}$'");
                t.HasCheckConstraint("ck_insurance_version_insured_relationship", "insured_relationship IS NULL OR insured_relationship IN ('insured','dependent')");
                t.HasCheckConstraint("ck_insurance_version_payer_number", "payer_number IS NULL OR payer_number ~ '^[0-9]{8}$'");
                t.HasCheckConstraint("ck_insurance_version_recipient_number", "recipient_number IS NULL OR recipient_number ~ '^[0-9]{7}$'");
                // 種類ごとの列。NULL を含む比べが素通りしないよう、IS NULL・IS NOT NULL だけで書く。
                t.HasCheckConstraint("ck_insurance_version_medical_columns", "kind <> 'medical' OR (insurer_number IS NOT NULL AND insured_number IS NOT NULL AND insured_relationship IS NOT NULL AND payer_number IS NULL AND recipient_number IS NULL)");
                t.HasCheckConstraint("ck_insurance_version_public_expense_columns", "kind <> 'public_expense' OR (payer_number IS NOT NULL AND insurer_number IS NULL AND insured_symbol IS NULL AND insured_number IS NULL AND insured_branch IS NULL AND insured_relationship IS NULL)");
                t.HasCheckConstraint("ck_insurance_version_period", "valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to");
                t.HasCheckConstraint("ck_insurance_version_reason_retracted", "change_kind <> 'retracted' OR reason IS NOT NULL");
                t.HasCheckConstraint("ck_insurance_version_reason_created", "change_kind <> 'created' OR reason IS NULL");
                t.HasCheckConstraint("ck_insurance_version_reason_text", "reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 500");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.InsuranceId, x.Version });
            entity.HasAlternateKey(x => new { x.TenantId, x.InsuranceId, x.Version, x.Status });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId, x.ChangeKind });
            entity.HasIndex(x => new { x.TenantId, x.PatientId });
            entity.HasOne<InsuranceRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.InsuranceId, x.PatientId, x.Kind })
                .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientId, e.Kind })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<InsuranceVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.InsuranceId, x.PrevVersion, x.PrevStatus })
                .HasPrincipalKey(x => new { x.TenantId, x.InsuranceId, x.Version, x.Status })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InsuranceVerificationRow>(entity =>
        {
            entity.ToTable("insurance_verification", t =>
                t.HasCheckConstraint("ck_insurance_verification_method", "method IN ('online_qualification','qualification_certificate','insurance_card','recipient_certificate','other')"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.RequestId });
            entity.HasIndex(x => new { x.TenantId, x.InsuranceId, x.VerifiedOn, x.RecordedAt }).IsDescending(false, false, true, true).HasDatabaseName("ix_insurance_verification_latest");
            entity.HasOne<InsuranceRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.InsuranceId, x.PatientId })
                .HasPrincipalKey(e => new { e.TenantId, e.Id, e.PatientId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InsuranceReviewAcknowledgementRow>(entity =>
        {
            entity.ToTable("insurance_review_acknowledgement", t =>
                t.HasCheckConstraint("ck_insurance_review_acknowledgement_change_kind", "change_kind IN ('updated','retracted')"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.AcknowledgedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.InsuranceVersionId });
            entity.HasOne<InsuranceVersionRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.InsuranceVersionId, x.PatientId, x.ChangeKind })
                .HasPrincipalKey(v => new { v.TenantId, v.Id, v.PatientId, v.ChangeKind })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
